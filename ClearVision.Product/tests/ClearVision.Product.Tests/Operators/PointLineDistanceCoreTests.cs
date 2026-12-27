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
public class PointLineDistanceCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareVersion110_CoreGenerationDependency_AndSingleParameterCnfRules()
    {
        var operatorType = typeof(PointLineDistanceOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("点线距离");
        meta.CategoryId.Should().Be(OperatorCategoryId.Measurement);
        meta.Version.Should().Be("1.1.0");

        var algorithmInfo = operatorType.GetCustomAttribute<AlgorithmInfoAttribute>(inherit: false);
        algorithmInfo.Should().NotBeNull();
        algorithmInfo!.CoreApi.Should().Contain(nameof(PointLineDistanceCore));

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(PointLineDistanceCore));

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(2);
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1, "each parameter must declare at most one CNF rule");

        var rulesByParam = rules.ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        rulesByParam["DistanceModel"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Required);
        rulesByParam["Unit"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Required);

        var metadata = new OperatorFactory().GetMetadata(OperatorType.PointLineDistance)!;
        metadata.InputPorts.Select(p => p.Name).Should().Equal("Point", "Line");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("Distance", "FootPoint");
        metadata.Parameters.Select(p => p.Name).Should().Equal("DistanceModel", "Unit");

        OperatorParameterConstraintEvaluator.Validate(
                metadata,
                new Dictionary<string, object?>
                {
                    ["DistanceModel"] = "Segment",
                    ["Unit"] = "Pixel"
                })
            .Should().BeEmpty();
    }

    [Theory]
    [InlineData("de-DE", "  infiniteline  ", "  pixel  ", "InfiniteLine")]
    [InlineData("tr-TR", "INFINITELINE", "PIXEL", "InfiniteLine")]
    [InlineData("tr-TR", "infiniteline", "pixel", "InfiniteLine")]
    [InlineData("de-DE", "segment", "Pixel", "Segment")]
    public void TryMeasure_UnderGermanAndTurkishCultures_ShouldParseEnumsAndInvariantNumbersWithoutThousandsCorruption(
        string cultureName,
        string rawModel,
        string rawUnit,
        string expectedCanonicalModel)
    {
        RunWithCulture(cultureName, () =>
        {
            var op = CreateOperator(("DistanceModel", rawModel), ("Unit", rawUnit));

            // 在 de-DE / tr-TR 下，"12.500" 若走 CurrentCulture 会被当作千分位句点误解析为 12500.0
            var inputs = new Dictionary<string, object>
            {
                ["Point"] = "(25.500, 12.500)",
                ["Line"] = new Dictionary<string, object>
                {
                    ["StartX"] = "0.500",
                    ["StartY"] = "2.500",
                    ["EndX"] = "10.500",
                    ["EndY"] = "2.500"
                }
            };

            PointLineDistanceCore.ValidateParameters(op).IsValid.Should().BeTrue();
            PointLineDistanceCore.TryMeasure(op, inputs, out var res, out var error).Should().BeTrue(error);
            res.CanonicalDistanceModel.Should().Be(expectedCanonicalModel);
            res.CanonicalUnit.Should().Be("Pixel");

            if (expectedCanonicalModel == "InfiniteLine")
            {
                res.DistanceModel.Should().Be(PointLineDistanceModel.InfiniteLine);
                res.Distance.Should().BeApproximately(10.0, 1e-12);
                res.SignedDistance.Should().BeApproximately(10.0, 1e-12);
                res.FootPointX.Should().BeApproximately(25.5, 1e-12);
                res.FootPointY.Should().BeApproximately(2.5, 1e-12);
                res.IsClamped.Should().BeFalse();
            }
            else
            {
                // Segment [0.5, 10.5] x {2.5}，点 (25.5, 12.5) 钳位到终点 (10.5, 2.5)，dx=15, dy=10
                res.DistanceModel.Should().Be(PointLineDistanceModel.Segment);
                res.Distance.Should().BeApproximately(Math.Sqrt(325.0), 1e-12);
                res.SignedDistance.Should().BeApproximately(Math.Sqrt(325.0), 1e-12);
                res.SignedPerpendicularDistance.Should().BeApproximately(10.0, 1e-12);
                res.FootPointX.Should().BeApproximately(10.5, 1e-12);
                res.FootPointY.Should().BeApproximately(2.5, 1e-12);
                res.IsClamped.Should().BeTrue();
            }

            // 区域逗号小数字符串 "12,5" 必须严格拒绝，绝不在 InvariantCulture 下按 AllowThousands 放大为 125
            var commaDecimalInputs = new Dictionary<string, object>
            {
                ["Point"] = new Dictionary<string, object> { ["X"] = "12,5", ["Y"] = "3.0" },
                ["Line"] = new LineData(0, 0, 10, 0)
            };
            PointLineDistanceCore.TryMeasure(op, commaDecimalInputs, out _, out _).Should().BeFalse();
        });
    }

    [Fact]
    public void ValidateParameters_And_TryMeasure_ShouldRejectInvalidAndNonStringSwallowedParameters()
    {
        var invalidCases = new[]
        {
            CreateOperator(("DistanceModel", "Ray")),
            CreateOperator(("DistanceModel", "")),
            CreateOperator(("DistanceModel", "   ")),
            CreateOperator(("DistanceModel", true)),
            CreateOperator(("DistanceModel", 1)),
            CreateOperator(("DistanceModel", new Dictionary<string, object> { ["mode"] = "Segment" })),
            CreateOperator(("DistanceModel", new object[] { "Segment" })),
            // 小写参数名过去会被 OperatorBase.FindParameter (StringComparer.Ordinal) 漏检并静默回退默认值
            CreateOperator(("distanceModel", "InvalidModel")),
            CreateOperator(("Unit", "Millimeter")),
            CreateOperator(("Unit", "")),
            CreateOperator(("Unit", false)),
            CreateOperator(("Unit", 0)),
            CreateOperator(("Unit", new Dictionary<string, object> { ["u"] = "Pixel" })),
            CreateOperator(("unit", "mm"))
        };

        var validInputs = new Dictionary<string, object>
        {
            ["Point"] = new Position(5.0, 4.0),
            ["Line"] = new LineData(0, 0, 10, 0)
        };

        foreach (var op in invalidCases)
        {
            PointLineDistanceCore.ValidateParameters(op).IsValid.Should().BeFalse();
            PointLineDistanceCore.TryMeasure(op, validInputs, out _, out _).Should().BeFalse();
        }

        // 同名重复参数必须拒绝
        var duplicateOp = new Operator("dup", OperatorType.PointLineDistance, 0, 0);
        duplicateOp.AddParameter(TestHelpers.CreateParameter("DistanceModel", "Segment", "enum"));
        duplicateOp.AddParameter(TestHelpers.CreateParameter("DistanceModel", "InfiniteLine", "enum"));
        PointLineDistanceCore.ValidateParameters(duplicateOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void MultiFormatPointAndLineParsing_ShouldSupportAllCanonicalPayloadsWithoutFloatNarrowing()
    {
        using var pointJsonObj = JsonDocument.Parse("""{"x": 15.25, "y": -6.5}""");
        using var pointJsonArr = JsonDocument.Parse("""[15.25, -6.5]""");
        using var pointJsonStr = JsonDocument.Parse("\"(15.25, -6.5)\"");

        object[] pointPayloads =
        [
            new Position(15.25, -6.5),
            new Point2d(15.25, -6.5),
            new Point2f(15.25f, -6.5f),
            new Vector2(15.25f, -6.5f),
            (15.25, -6.5),
            Tuple.Create(15.25, -6.5),
            new[] { 15.25, -6.5 },
            new Dictionary<string, object> { ["x"] = 15.25, ["y"] = -6.5, ["Score"] = 0.99 },
            new Hashtable { ["X"] = 15.25, ["Y"] = -6.5 },
            pointJsonObj.RootElement,
            pointJsonArr.RootElement,
            pointJsonStr.RootElement,
            "[15.25, -6.5]"
        ];

        foreach (var payload in pointPayloads)
        {
            PointLineDistanceCore.TryParsePointStrict(payload, "Point", out var pt, out var sigma, out var err)
                .Should().BeTrue($"payload type {payload.GetType().Name} should parse: {err}");
            pt.X.Should().BeApproximately(15.25, 1e-6);
            pt.Y.Should().BeApproximately(-6.5, 1e-6);
            sigma.Should().Be(0.05);
        }

        PointLineDistanceCore.TryParsePointStrict(new Point(12, 34), "Point", out var intPt, out var intSigma, out _)
            .Should().BeTrue();
        intPt.Should().Be(new PointLinePoint2D(12.0, 34.0));
        intSigma.Should().Be(0.5);

        using var lineJsonStartEnd = JsonDocument.Parse("""{"startX": 100000000.125, "startY": 200000000.25, "endX": 100000050.125, "endY": 200000000.25}""");
        using var lineJsonArr4 = JsonDocument.Parse("""[100000000.125, 200000000.25, 100000050.125, 200000000.25]""");
        using var lineJsonEndpoints = JsonDocument.Parse("""[{"X": 100000000.125, "Y": 200000000.25}, [100000050.125, 200000000.25]]""");

        object[] highPrecisionLinePayloads =
        [
            (new Position(100000000.125, 200000000.25), new Position(100000050.125, 200000000.25)),
            (new Point2d(100000000.125, 200000000.25), new Point2d(100000050.125, 200000000.25)),
            (100000000.125, 200000000.25, 100000050.125, 200000000.25),
            new[] { 100000000.125, 200000000.25, 100000050.125, 200000000.25 },
            new[] { new Position(100000000.125, 200000000.25), new Position(100000050.125, 200000000.25) },
            new Dictionary<string, object>
            {
                ["x1"] = 100000000.125,
                ["y1"] = 200000000.25,
                ["x2"] = 100000050.125,
                ["y2"] = 200000000.25
            },
            new Dictionary<string, object>
            {
                ["Start"] = new Position(100000000.125, 200000000.25),
                ["End"] = new Position(100000050.125, 200000000.25)
            },
            new Dictionary<string, object>
            {
                ["P1"] = (100000000.125, 200000000.25),
                ["P2"] = (100000050.125, 200000000.25)
            },
            new Hashtable
            {
                ["Point1"] = new Point2d(100000000.125, 200000000.25),
                ["Point2"] = new Point2d(100000050.125, 200000000.25)
            },
            lineJsonStartEnd.RootElement,
            lineJsonArr4.RootElement,
            lineJsonEndpoints.RootElement
        ];

        foreach (var linePayload in highPrecisionLinePayloads)
        {
            PointLineDistanceCore.TryParseLineStrict(linePayload, "Line", out var line, out var lineSigma, out var err)
                .Should().BeTrue($"line payload {linePayload.GetType().Name} should parse without float truncation: {err}");
            line.StartX.Should().Be(100000000.125);
            line.StartY.Should().Be(200000000.25);
            line.EndX.Should().Be(100000050.125);
            line.EndY.Should().Be(200000000.25);
            lineSigma.Should().Be(0.05);
        }

        PointLineDistanceCore.TryParseLineStrict(
                new LineSegmentPoint(new Point(10, 20), new Point(30, 40)),
                "Line",
                out var cvSeg,
                out var cvSegSigma,
                out _)
            .Should().BeTrue();
        cvSeg.Should().Be(new PointLineSegment2D(10, 20, 30, 40));
        cvSegSigma.Should().Be(0.5);
    }

    [Fact]
    public void StrictInputParsing_ShouldRejectBool_NonFinite_HashtableNull_CrossFamilyConflict_AndCaseCollision()
    {
        object?[] invalidPoints =
        [
            null,
            true,
            false,
            new Position(double.NaN, 1.0),
            new Position(1.0, double.PositiveInfinity),
            new Point2d(double.NegativeInfinity, 0.0),
            new Point2f(float.NaN, 0f),
            new Hashtable { ["X"] = 10.0, ["Y"] = null },
            new Hashtable { ["X"] = null, ["Y"] = null },
            new Dictionary<string, object> { ["X"] = true, ["Y"] = 2.0 },
            new Dictionary<string, object> { ["X"] = "NaN", ["Y"] = 2.0 },
            new Dictionary<string, object>(StringComparer.Ordinal) { ["x"] = 1.0, ["X"] = 2.0, ["Y"] = 3.0 },
            new object[] { 1.0, true },
            new object?[] { 1.0, null },
            new[] { 1.0, 2.0, 3.0 },
            "(10.0, 20.0]",
            "10.0, Infinity"
        ];

        foreach (var badPoint in invalidPoints)
        {
            PointLineDistanceCore.TryParsePointStrict(badPoint, "Point", out _, out _, out _)
                .Should().BeFalse($"bad point '{badPoint ?? "null"}' must fail closed");
        }

        object?[] invalidLines =
        [
            null,
            true,
            "0,0,10,0",
            new LineData(float.NaN, 0f, 10f, 0f),
            new LineData(0f, 0f, float.PositiveInfinity, 0f),
            // Hashtable null 值过去被 ?? 0.0 静默伪造为原点 (0,0)
            new Hashtable { ["StartX"] = null, ["StartY"] = null, ["EndX"] = 10.0, ["EndY"] = 0.0 },
            new Hashtable { ["X1"] = 0.0, ["Y1"] = 0.0, ["X2"] = 10.0, ["Y2"] = null },
            // 跨族冲突键（全套双族或半套混搭）必须失败关闭
            new Dictionary<string, object>
            {
                ["StartX"] = 0.0, ["StartY"] = 0.0, ["EndX"] = 10.0, ["EndY"] = 0.0,
                ["X1"] = 0.0, ["Y1"] = 50.0, ["X2"] = 10.0, ["Y2"] = 50.0
            },
            new Dictionary<string, object>
            {
                ["StartX"] = 99.0,
                ["X1"] = 0.0, ["Y1"] = 0.0, ["X2"] = 10.0, ["Y2"] = 0.0
            },
            new Dictionary<string, object>
            {
                ["Start"] = new Position(0, 0),
                ["End"] = new Position(10, 0),
                ["X1"] = 0.0
            },
            // 同字典大小写冲突键
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["StartX"] = 0.0, ["startx"] = 5.0, ["StartY"] = 0.0, ["EndX"] = 10.0, ["EndY"] = 0.0
            },
            new Dictionary<string, object>
            {
                ["StartX"] = false, ["StartY"] = 0.0, ["EndX"] = 10.0, ["EndY"] = 0.0
            },
            new[] { 0.0, 0.0, 10.0 }
        ];

        foreach (var badLine in invalidLines)
        {
            PointLineDistanceCore.TryParseLineStrict(badLine, "Line", out _, out _, out _)
                .Should().BeFalse($"bad line '{badLine ?? "null"}' must fail closed");
        }

        // 输入端口字典包含大小写冲突键 "Point" 与 "point" 时必须失败关闭
        var op = CreateOperator();
        var collidingPortInputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Point"] = new Position(1, 2),
            ["point"] = new Position(3, 4),
            ["Line"] = new LineData(0, 0, 10, 0)
        };
        PointLineDistanceCore.TryMeasure(op, collidingPortInputs, out _, out var portErr).Should().BeFalse();
        portErr.Should().Contain("Point");
    }

    [Theory]
    [InlineData(0.0, 0.0, false)]
    [InlineData(1e-9, 0.0, false)]
    [InlineData(6e-7, 8e-7, false)] // 原点处精确 hypot(6e-7, 8e-7) == 1e-6，必须 <= 1e-6 严格失败关闭
    [InlineData(1e-6, 0.0, false)]
    [InlineData(1.01e-6, 0.0, true)]
    public void TryMeasure_ZeroAndSubMicronReferenceLine_ShouldEnforceStrict1eMinus6FailClosedThreshold(
        double dx,
        double dy,
        bool expectedSuccess)
    {
        var op = CreateOperator(("DistanceModel", "InfiniteLine"));
        var inputs = new Dictionary<string, object>
        {
            ["Point"] = new Position(0.0, 5.0),
            ["Line"] = (0.0, 0.0, dx, dy)
        };

        var ok = PointLineDistanceCore.TryMeasure(op, inputs, out var res, out var error);
        ok.Should().Be(expectedSuccess);
        if (!expectedSuccess)
        {
            error.Should().Contain("[DegenerateGeometry]");
        }
        else
        {
            res.Distance.Should().BeApproximately(5.0, 1e-9);
        }

        // 极端双精度跨度溢出 (-1e308 -> +1e308) 必须安全拦截，不泄漏 NaN/Infinity
        var overflowInputs = new Dictionary<string, object>
        {
            ["Point"] = new Position(0.0, 0.0),
            ["Line"] = (-1e308, 0.0, 1e308, 0.0)
        };
        PointLineDistanceCore.TryMeasure(op, overflowInputs, out _, out var overflowErr).Should().BeFalse();
        overflowErr.Should().Contain("[DegenerateGeometry]");
    }

    [Fact]
    public void TryMeasure_At1e8LargeCoordinateOffset_ShouldEliminateCatastrophicCancellationAndPreserveGoldenSignedDistance()
    {
        const double offset = 1e8;
        // 3-4-5 倾斜有向线段：A = (offset + 1.25, offset + 2.5), B = A + (30, 40), L = 50
        // u = (0.6, 0.8), 左手法向 n = (-0.8, 0.6)
        var ax = offset + 1.25;
        var ay = offset + 2.50;
        var bx = ax + 30.0;
        var by = ay + 40.0;
        const double tTrue = 0.35;
        const double dTrue = 12.3456789;
        var expectedFootX = ax + (tTrue * 30.0); // offset + 11.75
        var expectedFootY = ay + (tTrue * 40.0); // offset + 16.50

        var leftPoint = new Position(
            expectedFootX + (dTrue * -0.8),
            expectedFootY + (dTrue * 0.6));
        var rightPoint = new Position(
            expectedFootX - (dTrue * -0.8),
            expectedFootY - (dTrue * 0.6));

        var lineDict = new Dictionary<string, object>
        {
            ["StartX"] = ax,
            ["StartY"] = ay,
            ["EndX"] = bx,
            ["EndY"] = by
        };

        var op = CreateOperator(("DistanceModel", "InfiniteLine"));

        PointLineDistanceCore.TryMeasure(
                op,
                new Dictionary<string, object> { ["Point"] = leftPoint, ["Line"] = lineDict },
                out var leftRes,
                out var leftErr)
            .Should().BeTrue(leftErr);
        leftRes.Distance.Should().BeApproximately(dTrue, 1e-7);
        leftRes.SignedDistance.Should().BeApproximately(dTrue, 1e-7);
        leftRes.SignedPerpendicularDistance.Should().BeApproximately(dTrue, 1e-7);
        leftRes.ProjectionFactor.Should().BeApproximately(tTrue, 1e-9);
        leftRes.FootPointX.Should().BeApproximately(expectedFootX, 1e-7);
        leftRes.FootPointY.Should().BeApproximately(expectedFootY, 1e-7);

        PointLineDistanceCore.TryMeasure(
                op,
                new Dictionary<string, object> { ["Point"] = rightPoint, ["Line"] = lineDict },
                out var rightRes,
                out var rightErr)
            .Should().BeTrue(rightErr);
        rightRes.Distance.Should().BeApproximately(dTrue, 1e-7);
        rightRes.SignedDistance.Should().BeApproximately(-dTrue, 1e-7);
        rightRes.SignedPerpendicularDistance.Should().BeApproximately(-dTrue, 1e-7);
        rightRes.FootPointX.Should().BeApproximately(expectedFootX, 1e-7);
        rightRes.FootPointY.Should().BeApproximately(expectedFootY, 1e-7);

        // 非对称超长线段：起点在 (0, 0)，终点与待测点均在 (1e8, 1e8) 附近，验证最近端点锚定同样消除 1e8 抵消
        var asymmetricLine = (0.0, 0.0, offset, offset);
        var invSqrt2 = Math.Sqrt(0.5);
        var nearEndPoint = new Position(
            offset + (-dTrue * invSqrt2),
            offset + (dTrue * invSqrt2));
        PointLineDistanceCore.TryMeasure(
                op,
                new Dictionary<string, object> { ["Point"] = nearEndPoint, ["Line"] = asymmetricLine },
                out var asymRes,
                out var asymErr)
            .Should().BeTrue(asymErr);
        asymRes.Distance.Should().BeApproximately(dTrue, 1e-7);
        asymRes.SignedDistance.Should().BeApproximately(dTrue, 1e-7);
        asymRes.ProjectionFactor.Should().BeApproximately(1.0, 1e-12);
    }

    [Fact]
    public void SegmentVsInfiniteLine_ClampingBoundaries_ShouldHandleBeforeStart_Interior_ExactEndpoints_AndBeyondEnd()
    {
        var line = (10.0, 20.0, 30.0, 20.0); // 水平有向线段 L = 20, u = (1, 0), n = (0, 1)
        var segOp = CreateOperator(("DistanceModel", "Segment"));
        var infOp = CreateOperator(("DistanceModel", "InfiniteLine"));

        // 1. t < 0: P = (4, 12) => t = -6 / 20 = -0.3, s_perp = -8
        var pBefore = new Position(4.0, 12.0);
        PointLineDistanceCore.TryMeasure(segOp, new Dictionary<string, object> { ["Point"] = pBefore, ["Line"] = line }, out var segBefore, out _).Should().BeTrue();
        segBefore.ProjectionFactor.Should().BeApproximately(-0.3, 1e-12);
        segBefore.ClampedProjectionFactor.Should().Be(0.0);
        segBefore.IsClamped.Should().BeTrue();
        segBefore.FootPoint.Should().Be(new Position(10.0, 20.0));
        segBefore.Distance.Should().BeApproximately(10.0, 1e-12); // hypot(-6, -8) = 10
        segBefore.SignedDistance.Should().BeApproximately(-10.0, 1e-12);
        segBefore.SignedPerpendicularDistance.Should().BeApproximately(-8.0, 1e-12);

        PointLineDistanceCore.TryMeasure(infOp, new Dictionary<string, object> { ["Point"] = pBefore, ["Line"] = line }, out var infBefore, out _).Should().BeTrue();
        infBefore.IsClamped.Should().BeFalse();
        infBefore.FootPoint.Should().Be(new Position(4.0, 20.0));
        infBefore.Distance.Should().BeApproximately(8.0, 1e-12);
        infBefore.SignedDistance.Should().BeApproximately(-8.0, 1e-12);

        // 2. t == 0 与 t == 1 精确边界（IsClamped 应为 false，Segment 与 InfiniteLine 完全一致）
        foreach (var (px, expectedT, expectedFootX) in new[] { (10.0, 0.0, 10.0), (22.0, 0.6, 22.0), (30.0, 1.0, 30.0) })
        {
            var p = new Position(px, 27.5);
            PointLineDistanceCore.TryMeasure(segOp, new Dictionary<string, object> { ["Point"] = p, ["Line"] = line }, out var sRes, out _).Should().BeTrue();
            PointLineDistanceCore.TryMeasure(infOp, new Dictionary<string, object> { ["Point"] = p, ["Line"] = line }, out var iRes, out _).Should().BeTrue();

            sRes.IsClamped.Should().BeFalse();
            sRes.ProjectionFactor.Should().BeApproximately(expectedT, 1e-12);
            sRes.ClampedProjectionFactor.Should().BeApproximately(expectedT, 1e-12);
            sRes.FootPointX.Should().BeApproximately(expectedFootX, 1e-12);
            sRes.FootPointY.Should().BeApproximately(20.0, 1e-12);
            sRes.Distance.Should().BeApproximately(7.5, 1e-12);
            sRes.SignedDistance.Should().BeApproximately(7.5, 1e-12);
            sRes.UncertaintyPx.Should().BeApproximately(iRes.UncertaintyPx, 1e-15);
        }

        // 3. t > 1: P = (33, 24) => t = 23 / 20 = 1.15, s_perp = +4
        var pAfter = new Position(33.0, 24.0);
        PointLineDistanceCore.TryMeasure(segOp, new Dictionary<string, object> { ["Point"] = pAfter, ["Line"] = line }, out var segAfter, out _).Should().BeTrue();
        segAfter.ProjectionFactor.Should().BeApproximately(1.15, 1e-12);
        segAfter.ClampedProjectionFactor.Should().Be(1.0);
        segAfter.IsClamped.Should().BeTrue();
        segAfter.FootPoint.Should().Be(new Position(30.0, 20.0));
        segAfter.Distance.Should().BeApproximately(5.0, 1e-12); // hypot(3, 4) = 5
        segAfter.SignedDistance.Should().BeApproximately(5.0, 1e-12);
        segAfter.SignedPerpendicularDistance.Should().BeApproximately(4.0, 1e-12);
    }

    [Fact]
    public void UncertaintyPropagation_ShouldBeStrictlyTranslationInvariantAt1e8_AndNonZeroWhenPointLiesOnLine()
    {
        var op = CreateOperator(("DistanceModel", "InfiniteLine"));

        // 原点附近亚像素输入
        PointLineDistanceCore.TryMeasure(
                op,
                new Dictionary<string, object>
                {
                    ["Point"] = new Position(20.25, 10.50),
                    ["Line"] = (0.25, 0.25, 40.25, 0.25)
                },
                out var originRes,
                out _)
            .Should().BeTrue();

        // 整体平移 (1e8, -1e8)：双精度保留 .25 亚像素小数，且解析雅可比严格平移不变
        const double shiftX = 1e8;
        const double shiftY = -1e8;
        PointLineDistanceCore.TryMeasure(
                op,
                new Dictionary<string, object>
                {
                    ["Point"] = new Position(shiftX + 20.25, shiftY + 10.50),
                    ["Line"] = (shiftX + 0.25, shiftY + 0.25, shiftX + 40.25, shiftY + 0.25)
                },
                out var shiftedRes,
                out _)
            .Should().BeTrue();

        // t = 0.5, sigmaP = 0.05, sigmaL = 0.05 => 0.05 * sqrt(1 + 0.25 + 0.25) = 0.05 * sqrt(1.5)
        var expectedSigma = 0.05 * Math.Sqrt(1.5);
        originRes.UncertaintyPx.Should().BeApproximately(expectedSigma, 1e-15);
        shiftedRes.UncertaintyPx.Should().BeApproximately(originRes.UncertaintyPx, 1e-15);
        shiftedRes.Confidence.Should().BeApproximately(originRes.Confidence, 1e-15);

        // 待测点恰位于直线上（d = 0）：旧版中心有限差分对 |±h| 求导会退化为 0，解析雅可比应保持真实正值不确定度
        PointLineDistanceCore.TryMeasure(
                op,
                new Dictionary<string, object>
                {
                    ["Point"] = new Position(20.25, 0.25),
                    ["Line"] = (0.25, 0.25, 40.25, 0.25)
                },
                out var zeroDistRes,
                out _)
            .Should().BeTrue();
        zeroDistRes.Distance.Should().Be(0.0);
        zeroDistRes.SignedDistance.Should().Be(0.0);
        zeroDistRes.UncertaintyPx.Should().BeApproximately(expectedSigma, 1e-15);
    }

    [Fact]
    public void LiangBarskyViewportClipping_And_OverlayPlan_ShouldClampFarFieldCoordinatesWithinFixedPoint16384Limit()
    {
        var op = CreateOperator(("DistanceModel", "InfiniteLine"));

        // 跨越 (-1e8, 200) -> (+1e8, 200) 的超远场线段与远场待测点 (320, 1e8)
        PointLineDistanceCore.TryMeasure(
                op,
                new Dictionary<string, object>
                {
                    ["Point"] = new Position(320.0, 1e8),
                    ["Line"] = (-1e8, 200.0, 1e8, 200.0)
                },
                out var farCrossing,
                out var err)
            .Should().BeTrue(err);

        var plan = PointLineDistanceCore.BuildOverlayPlan(farCrossing, imageWidth: 640, imageHeight: 480);
        plan.Segments.Should().NotBeEmpty();
        foreach (var seg in plan.Segments)
        {
            seg.StartX.Should().BeInRange(-PointLineDistanceCore.SafeFixedPointDrawLimit, PointLineDistanceCore.SafeFixedPointDrawLimit);
            seg.StartY.Should().BeInRange(-PointLineDistanceCore.SafeFixedPointDrawLimit, PointLineDistanceCore.SafeFixedPointDrawLimit);
            seg.EndX.Should().BeInRange(-PointLineDistanceCore.SafeFixedPointDrawLimit, PointLineDistanceCore.SafeFixedPointDrawLimit);
            seg.EndY.Should().BeInRange(-PointLineDistanceCore.SafeFixedPointDrawLimit, PointLineDistanceCore.SafeFixedPointDrawLimit);
        }

        // 垂足 (320, 200) 在视口内应保留标记，远场点 (320, 1e8) 在视口外不应生成溢出圆标记
        plan.Markers.Should().ContainSingle(m => m.Role == PointLineOverlayRole.FootPointMarker && m.CenterX == 320 && m.CenterY == 200);
        plan.Markers.Should().NotContain(m => m.Role == PointLineOverlayRole.QueryPointMarker);
        plan.LabelAnchor.X.Should().BeInRange(0, 639);
        plan.LabelAnchor.Y.Should().BeInRange(0, 479);

        // 超大图 (40000 x 40000) 视口裁剪包络自身亦须严格不超过 ±16384
        var hugeViewport = PointLineDistanceCore.CreateSafeViewport(40_000, 40_000);
        PointLineDistanceCore.TryClipSegmentLiangBarsky(-1e9, -1e9, 1e9, 1e9, hugeViewport, out var hugeClipped)
            .Should().BeTrue();
        Math.Abs(hugeClipped.StartX).Should().BeLessThanOrEqualTo(PointLineDistanceCore.SafeFixedPointDrawLimit);
        Math.Abs(hugeClipped.StartY).Should().BeLessThanOrEqualTo(PointLineDistanceCore.SafeFixedPointDrawLimit);
        Math.Abs(hugeClipped.EndX).Should().BeLessThanOrEqualTo(PointLineDistanceCore.SafeFixedPointDrawLimit);
        Math.Abs(hugeClipped.EndY).Should().BeLessThanOrEqualTo(PointLineDistanceCore.SafeFixedPointDrawLimit);

        // 完全处于视场外的远场几何应安全裁剪为空，且双精度跨度溢出安全返回 false
        var viewport640 = PointLineDistanceCore.CreateSafeViewport(640, 480);
        PointLineDistanceCore.TryClipSegmentLiangBarsky(1e8, 1e8, 1e8 + 100.0, 1e8 + 100.0, viewport640, out _)
            .Should().BeFalse();
        PointLineDistanceCore.TryClipSegmentLiangBarsky(-1e308, 0.0, 1e308, 0.0, viewport640, out _)
            .Should().BeFalse();
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("point-line-core-test", OperatorType.PointLineDistance, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(TestHelpers.CreateParameter(name, value, "enum"));
        }

        return op;
    }

    [Fact]
    public void TryResolveParameters_WithExactAndCaseVariantDuplicateParameter_ShouldFailClosed()
    {
        var op = new Operator("PointLineDup", OperatorType.PointLineDistance, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "DistanceModel", "DistanceModel", string.Empty, "string", "Segment"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "distancemodel", "distancemodel", string.Empty, "string", "InfiniteLine"));

        PointLineDistanceCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("Duplicate");
    }

    private static void RunWithCulture(string cultureName, Action assertion)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var target = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = target;
            CultureInfo.CurrentUICulture = target;
            assertion();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }
}
