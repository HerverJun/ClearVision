using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class RoiTransformCoreTests
{
    [Fact]
    public void OperatorAttributes_ShouldDeclareCoreDependency_ReconciledPorts_AndNoImagePorts()
    {
        var operatorClrType = typeof(RoiTransformOperator);
        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();

        dependencies.Should().Contain(typeof(RoiTransformCore));

        var metadata = new OperatorFactory().GetMetadata(OperatorType.RoiTransform)!;
        metadata.InputPorts.Select(p => p.Name).Should().Equal("BaseRoi", "Matches");
        metadata.InputPorts.Should().NotContain(p => p.DataType == PortDataType.Image);
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("SearchRegion");
        metadata.Parameters.Should().ContainSingle(p => p.Name == "MatchIndex");
        var angleConvention = metadata.Parameters.Should().ContainSingle(p => p.Name == "AngleConvention").Subject;
        angleConvention.DefaultValue.Should().Be(RoiTransformCore.DefaultAngleConvention);
        metadata.ImageInputContracts.Should().BeEmpty();
        metadata.ParameterConstraints.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(2L)]
    [InlineData(3.0)]
    [InlineData("0")]
    [InlineData("12")]
    [InlineData(" 8.0 ")]
    public void ValidateParameters_WithValidIntegralMatchIndex_ShouldSucceed(object rawValue)
    {
        var op = CreateOperator(("MatchIndex", rawValue));

        var validation = RoiTransformCore.ValidateParameters(op);

        validation.IsValid.Should().BeTrue(validation.Errors.FirstOrDefault());
    }

    [Fact]
    public void ValidateParameters_WithoutMatchIndexParameter_ShouldDefaultToZeroAndSucceed()
    {
        var op = new Operator("roi", OperatorType.RoiTransform, 0, 0);

        RoiTransformCore.ValidateParameters(op).IsValid.Should().BeTrue();
        RoiTransformCore.TryResolveMatchIndex(op, out var idx, out var error).Should().BeTrue(error);
        idx.Should().Be(0);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-100)]
    [InlineData(101)]
    [InlineData(999)]
    [InlineData(1.5)]
    [InlineData(-0.25)]
    [InlineData("1.5")]
    [InlineData("1,5")]
    [InlineData("2,0")]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(long.MaxValue)]
    public void ValidateParameters_WithOutOfRangeOrMalformedMatchIndex_ShouldFailClosed(object rawValue)
    {
        var op = CreateOperator(("MatchIndex", rawValue));

        var validation = RoiTransformCore.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void StrictNumericParsers_ShouldRejectNonFiniteBooleansAndOverflows()
    {
        RoiTransformCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(double.NegativeInfinity, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(float.NaN, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(float.PositiveInfinity, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(true, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(false, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(2_147_483_648.0, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(-2_147_483_649.0, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(ulong.MaxValue, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictInt(uint.MaxValue, out _).Should().BeFalse();

        using var boolDoc = JsonDocument.Parse("true");
        RoiTransformCore.TryParseStrictInt(boolDoc.RootElement, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictDouble(boolDoc.RootElement, out _).Should().BeFalse();

        RoiTransformCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictDouble(float.NegativeInfinity, out _).Should().BeFalse();
        RoiTransformCore.TryParseStrictDouble(true, out _).Should().BeFalse();

        RoiTransformCore.TryParseStrictInt(42.0, out var parsedInt).Should().BeTrue();
        parsedInt.Should().Be(42);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void TryExecute_UnderDeDeAndTrTrCultures_ShouldParseInvariantNumbersAndCaseInsensitiveKeys(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            // tr-TR 下 'I'/'i' 大小写映射测试（matchindex / width / height / position）
            var op = CreateOperator(("matchindex", "1.0"));
            var inputs = new Dictionary<string, object>
            {
                ["baseroi"] = new Dictionary<string, object>
                {
                    ["x"] = "60",
                    ["y"] = "80.0",
                    ["width"] = 100.0,
                    ["height"] = 60
                },
                ["matches"] = new object[]
                {
                    new Dictionary<string, object> { ["centerx"] = "10.0", ["centery"] = "20.0" },
                    new Dictionary<string, object>
                    {
                        ["position"] = new Dictionary<string, object>
                        {
                            ["x"] = "165.25",
                            ["y"] = "91.25"
                        },
                        ["angle"] = "0.0",
                        ["scale"] = "1.0"
                    }
                }
            };

            var ok = RoiTransformCore.TryExecute(op, inputs, out var result, out var error);
            ok.Should().BeTrue(error);
            // 若在 de-DE 下误将 "165.25" 按千分位解析为 16525，此处 X 将偏移上万像素
            result.Pose.CenterX.Should().Be(165.25);
            result.Pose.CenterY.Should().Be(91.25);
            result.SearchRegion.Should().Be(new RoiTransformRect(115, 61, 101, 61));

            // 逗号小数字符串在任何区域性下均不得被误解析为千分位整数
            var commaOp = CreateOperator(("MatchIndex", "2,0"));
            RoiTransformCore.ValidateParameters(commaOp).IsValid.Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void TryParseBaseRoi_ShouldSupportRectValueObjectsJsonDictionariesAndAnonymousTypes()
    {
        RoiTransformCore.TryParseBaseRoi(new Rect(10, 20, 30, 40), out var r1, out var err1).Should().BeTrue(err1);
        r1.Should().Be(new RoiTransformRect(10, 20, 30, 40));

        RoiTransformCore.TryParseBaseRoi(new Rect2f(10f, 20f, 30f, 40f), out var r2, out var err2).Should().BeTrue(err2);
        r2.Should().Be(new RoiTransformRect(10, 20, 30, 40));

        RoiTransformCore.TryParseBaseRoi(new Rect2d(-5.0, 12.0, 50.0, 25.0), out var r3, out var err3).Should().BeTrue(err3);
        r3.Should().Be(new RoiTransformRect(-5, 12, 50, 25));

        RoiTransformCore.TryParseBaseRoi(new RegionOfInterest("roi", 5, 6, 70, 80), out var r4, out var err4).Should().BeTrue(err4);
        r4.Should().Be(new RoiTransformRect(5, 6, 70, 80));

        var legacyHashtable = new Hashtable { ["x"] = 1, ["Y"] = 2, ["WIDTH"] = 33, ["height"] = 44 };
        RoiTransformCore.TryParseBaseRoi(legacyHashtable, out var r5, out var err5).Should().BeTrue(err5);
        r5.Should().Be(new RoiTransformRect(1, 2, 33, 44));

        var customReadOnly = new PureReadOnlyStringDictionary(new Dictionary<string, object>
        {
            ["X"] = 15,
            ["Y"] = 25,
            ["Width"] = 35,
            ["Height"] = 45
        });
        RoiTransformCore.TryParseBaseRoi(customReadOnly, out var r6, out var err6).Should().BeTrue(err6);
        r6.Should().Be(new RoiTransformRect(15, 25, 35, 45));

        using var jsonDoc = JsonDocument.Parse("""{"x":12,"y":34,"width":56,"height":78}""");
        RoiTransformCore.TryParseBaseRoi(jsonDoc.RootElement, out var r7, out var err7).Should().BeTrue(err7);
        r7.Should().Be(new RoiTransformRect(12, 34, 56, 78));

        RoiTransformCore.TryParseBaseRoi("""{"X":7,"Y":8,"Width":9,"Height":10}""", out var r8, out var err8).Should().BeTrue(err8);
        r8.Should().Be(new RoiTransformRect(7, 8, 9, 10));

        RoiTransformCore.TryParseBaseRoi(new { X = 3, Y = 4, Width = 50, Height = 60 }, out var r9, out var err9).Should().BeTrue(err9);
        r9.Should().Be(new RoiTransformRect(3, 4, 50, 60));
    }

    [Fact]
    public void TryParseBaseRoi_WithZeroNegativeFractionalNonFiniteOrOverflow_ShouldFailClosed()
    {
        RoiTransformCore.TryParseBaseRoi(new Rect(10, 20, 0, 40), out _, out _).Should().BeFalse();
        RoiTransformCore.TryParseBaseRoi(new Rect(10, 20, 30, -5), out _, out _).Should().BeFalse();
        RoiTransformCore.TryParseBaseRoi(new Rect2d(10, 20, 30.5, 40), out _, out _).Should().BeFalse();
        RoiTransformCore.TryParseBaseRoi(new Rect2d(double.NaN, 20, 30, 40), out _, out _).Should().BeFalse();
        RoiTransformCore.TryParseBaseRoi(new Rect(int.MaxValue - 5, 0, 10, 20), out _, out _).Should().BeFalse();

        var nanDict = new Dictionary<string, object>
        {
            ["X"] = double.NaN,
            ["Y"] = 0,
            ["Width"] = 20,
            ["Height"] = 20
        };
        RoiTransformCore.TryParseBaseRoi(nanDict, out _, out _).Should().BeFalse();

        var overflowLongDict = new Dictionary<string, object>
        {
            ["X"] = 5_000_000_000L,
            ["Y"] = 0,
            ["Width"] = 20,
            ["Height"] = 20
        };
        RoiTransformCore.TryParseBaseRoi(overflowLongDict, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveMatchPose_SingleMatchWithNonZeroMatchIndex_ShouldFailClosed()
    {
        var singleDict = new Dictionary<string, object>
        {
            ["CenterX"] = 100.0,
            ["CenterY"] = 200.0
        };

        RoiTransformCore.TryResolveMatchPose(singleDict, 0, out var pose0, out var err0).Should().BeTrue(err0);
        pose0.CenterX.Should().Be(100.0);
        pose0.CenterY.Should().Be(200.0);

        RoiTransformCore.TryResolveMatchPose(singleDict, 1, out _, out var err1).Should().BeFalse();
        err1.Should().Contain("MatchIndex");

        var singlePosition = new Position(50.0, 60.0);
        RoiTransformCore.TryResolveMatchPose(singlePosition, 0, out _, out _).Should().BeTrue();
        RoiTransformCore.TryResolveMatchPose(singlePosition, 2, out _, out _).Should().BeFalse();

        using var singleJson = JsonDocument.Parse("""{"CenterX":100,"CenterY":200}""");
        RoiTransformCore.TryResolveMatchPose(singleJson.RootElement, 0, out _, out _).Should().BeTrue();
        RoiTransformCore.TryResolveMatchPose(singleJson.RootElement, 1, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveMatchPose_ShouldSupportUpstreamFormats_ReadOnlyDict_OpenCvPoints_AnonymousBbox_AndPlanarMatchResult()
    {
        // 1. 纯 IReadOnlyDictionary（不实现 IDictionary）不得被误判为 KeyValuePair 列表
        var roMatch = new PureReadOnlyStringDictionary(new Dictionary<string, object>
        {
            ["Center"] = new Point2d(123.5, 234.25),
            ["AngleDeg"] = 15.0,
            ["ScaleFactor"] = 1.5
        });
        RoiTransformCore.TryResolveMatchPose(roMatch, 0, out var poseRo, out var errRo).Should().BeTrue(errRo);
        poseRo.Should().Be(new RoiTransformPose(123.5, 234.25, 15.0, 1.5));

        // 2. PyramidShapeMatch 输出的 OpenCvSharp.Point Position 字段
        var pyramidMatch = new Dictionary<string, object>
        {
            ["Position"] = new Point(140, 95),
            ["Angle"] = -30.0,
            ["Scale"] = 1.0
        };
        RoiTransformCore.TryResolveMatchPose(pyramidMatch, 0, out var posePyr, out var errPyr).Should().BeTrue(errPyr);
        posePyr.Should().Be(new RoiTransformPose(140.0, 95.0, -30.0, 1.0));

        // 3. LocalDeformableMatching 输出的匿名 BoundingBox 对象 new { X, Y, Width, Height }
        var deformableMatch = new Dictionary<string, object>
        {
            ["BoundingBox"] = new { X = 40, Y = 60, Width = 80, Height = 50 },
            ["Corners"] = new List<Position>()
        };
        RoiTransformCore.TryResolveMatchPose(deformableMatch, 0, out var poseDef, out var errDef).Should().BeTrue(errDef);
        poseDef.CenterX.Should().Be(80.0);
        poseDef.CenterY.Should().Be(85.0);

        // 4. PlanarMatching 顶层字典：内嵌 MatchResult 仅含诊断统计字段，应自动回退读取外层 Center
        var planarOutput = new Dictionary<string, object>
        {
            ["Center"] = new Position(210.5, 180.25),
            ["Corners"] = new List<Position>
            {
                new(190.5, 160.25),
                new(230.5, 160.25),
                new(230.5, 200.25),
                new(190.5, 200.25)
            },
            ["MatchResult"] = new Dictionary<string, object>
            {
                ["Method"] = "FeatureHomography:ORB",
                ["VerificationPassed"] = true,
                ["InlierCount"] = 24
            }
        };
        RoiTransformCore.TryResolveMatchPose(planarOutput, 0, out var posePlanar, out var errPlanar).Should().BeTrue(errPlanar);
        posePlanar.CenterX.Should().Be(210.5);
        posePlanar.CenterY.Should().Be(180.25);

        // 5. DetectionList / DetectionResult 强类型目标检测输出
        var detections = new DetectionList(new[]
        {
            new DetectionResult("bolt", 0.9f, 10f, 20f, 30f, 40f),
            new DetectionResult("nut", 0.95f, 100f, 200f, 50f, 60f)
        });
        RoiTransformCore.TryResolveMatchPose(detections, 1, out var poseDet, out var errDet).Should().BeTrue(errDet);
        poseDet.CenterX.Should().Be(125.0);
        poseDet.CenterY.Should().Be(230.0);

        // 6. JsonElement 数组与非正有限 Scale <= 0 自动重置 1.0 兼容契约
        using var jsonMatches = JsonDocument.Parse("""
            [
              {"Corners":[{"x":0,"y":0},{"x":20,"y":0},{"x":20,"y":10},{"x":0,"y":10}],"Rotation":-90,"Scale":0}
            ]
            """);
        RoiTransformCore.TryResolveMatchPose(jsonMatches.RootElement, 0, out var poseJson, out var errJson).Should().BeTrue(errJson);
        poseJson.Should().Be(new RoiTransformPose(10.0, 5.0, -90.0, 1.0));
    }

    [Fact]
    public void TryResolveMatchPose_WithEmptyOutOfBoundsCorruptCornersCyclicOrNonFiniteFields_ShouldFailClosed()
    {
        // 空列表与越界索引
        RoiTransformCore.TryResolveMatchPose(Array.Empty<object>(), 0, out _, out _).Should().BeFalse();
        var oneItemList = new[] { new Dictionary<string, object> { ["CenterX"] = 10.0, ["CenterY"] = 20.0 } };
        RoiTransformCore.TryResolveMatchPose(oneItemList, 1, out _, out _).Should().BeFalse();

        // Corners 含单个 NaN 坏点时严禁静默跳过导致质心偏移
        var partiallyCorruptCorners = new Dictionary<string, object>
        {
            ["Corners"] = new object[]
            {
                new Position(0, 0),
                new Position(100, 0),
                new Position(double.NaN, 100),
                new Position(0, 100)
            }
        };
        RoiTransformCore.TryResolveMatchPose(partiallyCorruptCorners, 0, out _, out _).Should().BeFalse();

        // 非有限 Angle / Scale / 坐标
        RoiTransformCore.TryResolveMatchPose(
            new Dictionary<string, object> { ["CenterX"] = double.NaN, ["CenterY"] = 10.0 },
            0, out _, out _).Should().BeFalse();
        RoiTransformCore.TryResolveMatchPose(
            new Dictionary<string, object> { ["CenterX"] = 10.0, ["CenterY"] = 20.0, ["Angle"] = double.PositiveInfinity },
            0, out _, out _).Should().BeFalse();
        RoiTransformCore.TryResolveMatchPose(
            new Dictionary<string, object> { ["CenterX"] = 10.0, ["CenterY"] = 20.0, ["Scale"] = double.NaN },
            0, out _, out _).Should().BeFalse();

        // 退化 BoundingBox (Width <= 0)
        RoiTransformCore.TryResolveMatchPose(
            new Dictionary<string, object> { ["BoundingBox"] = new { X = 10, Y = 20, Width = 0, Height = 30 } },
            0, out _, out _).Should().BeFalse();

        // 内嵌 MatchResult 含损坏 NaN 时严禁静默回退外层字段
        var corruptNested = new Dictionary<string, object>
        {
            ["X"] = 50.0,
            ["Y"] = 60.0,
            ["MatchResult"] = new Dictionary<string, object>
            {
                ["CenterX"] = double.NaN,
                ["CenterY"] = 60.0
            }
        };
        RoiTransformCore.TryResolveMatchPose(corruptNested, 0, out _, out _).Should().BeFalse();

        // 自引用循环 MatchResult 防栈溢出
        var cyclic = new Dictionary<string, object> { ["X"] = 10.0, ["Y"] = 20.0 };
        cyclic["MatchResult"] = cyclic;
        RoiTransformCore.TryResolveMatchPose(cyclic, 0, out _, out var cyclicErr).Should().BeFalse();
        cyclicErr.Should().Contain("Cyclic");

        // GradientShapeMatcher 空匹配结构体 ShapeMatchResult.Empty
        RoiTransformCore.TryResolveMatchPose(ShapeMatchResult.Empty, 0, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(0.0, 100, 200, 40, 20)]
    [InlineData(90.0, 110, 190, 20, 40)]
    [InlineData(-90.0, 110, 190, 20, 40)]
    [InlineData(180.0, 100, 200, 40, 20)]
    [InlineData(-180.0, 100, 200, 40, 20)]
    [InlineData(270.0, 110, 190, 20, 40)]
    [InlineData(360.0, 100, 200, 40, 20)]
    public void TryTransformRoi_CardinalAngles_ShouldHaveExactDimensionsWithoutFloatingPointBloat(
        double angleDeg,
        int expectedX,
        int expectedY,
        int expectedW,
        int expectedH)
    {
        var baseRoi = new RoiTransformRect(100, 200, 40, 20); // Center = (120, 210)
        var pose = new RoiTransformPose(120.0, 210.0, angleDeg, 1.0);

        var ok = RoiTransformCore.TryTransformRoi(baseRoi, pose, out var result, out var error);

        ok.Should().BeTrue(error);
        result.SearchRegion.Should().Be(new RoiTransformRect(expectedX, expectedY, expectedW, expectedH));
    }

    [Fact]
    public void TryTransformRoi_45Degrees_AndRotationDirection_ShouldMatchOpenCvGetRotationMatrix2DConvention()
    {
        // 100x60 绕中心 (50, 30) 旋转 45°: halfExtent = (50 + 30) * sqrt(2)/2 = 40*sqrt(2) ≈ 56.56854249
        // X: [50 - 56.5685, 50 + 56.5685] = [-6.5685, 106.5685] -> [-7, 107], Width = 114
        // Y: [30 - 56.5685, 30 + 56.5685] = [-26.5685, 86.5685] -> [-27, 87], Height = 114
        var baseRoi = new RoiTransformRect(0, 0, 100, 60);
        var ok45 = RoiTransformCore.TryTransformRoi(
            baseRoi,
            new RoiTransformPose(50.0, 30.0, 45.0, 1.0),
            out var res45,
            out var err45);

        ok45.Should().BeTrue(err45);
        res45.SearchRegion.Should().Be(new RoiTransformRect(-7, -27, 114, 114));
        res45.SearchRegion.CenterX.Should().Be(50.0);
        res45.SearchRegion.CenterY.Should().Be(30.0);

        // 验证显式 OpenCvCounterClockwise 保持逆时针正角约定（与 Cv2.GetRotationMatrix2D 一致）：
        // TopRight 局部向量 (+50, -30) 在 +90° (cos=0, sin=1) 下变换为:
        // dx' = +50*0 + (-30)*1 = -30, dy' = -50*1 + (-30)*0 = -50 -> (50 - 30, 30 - 50) = (20, -20)
        var ok90Ccw = RoiTransformCore.TryTransformRoi(
            baseRoi,
            new RoiTransformPose(50.0, 30.0, 90.0, 1.0),
            RoiTransformAngleConvention.OpenCvCounterClockwise,
            out var res90Ccw,
            out var err90Ccw);

        ok90Ccw.Should().BeTrue(err90Ccw);
        res90Ccw.AngleConvention.Should().Be(RoiTransformAngleConvention.OpenCvCounterClockwise);
        res90Ccw.TopRight.X.Should().BeApproximately(20.0, 1e-12);
        res90Ccw.TopRight.Y.Should().BeApproximately(-20.0, 1e-12);

        // 验证默认 ImageClockwise（图像系 Y 向下顺时针为正，与 PointAlignment / PointCorrection / PositionCorrection 一致）：
        // TopRight 局部向量 (+50, -30) 在 +90° (cos=0, sin=1) 下变换为:
        // dx' = +50*0 - (-30)*1 = +30, dy' = +50*1 + (-30)*0 = +50 -> (50 + 30, 30 + 50) = (80, 80)
        var ok90Cw = RoiTransformCore.TryTransformRoi(
            baseRoi,
            new RoiTransformPose(50.0, 30.0, 90.0, 1.0),
            out var res90Cw,
            out var err90Cw);

        ok90Cw.Should().BeTrue(err90Cw);
        res90Cw.AngleConvention.Should().Be(RoiTransformAngleConvention.ImageClockwise);
        res90Cw.TopRight.X.Should().BeApproximately(80.0, 1e-12);
        res90Cw.TopRight.Y.Should().BeApproximately(80.0, 1e-12);
    }

    [Fact]
    public void NormalizeAngleDegrees_ShouldEnforceHalfOpenMinus180To180_ConsistentWithAlignmentChain()
    {
        // -0.0 与 ±360 整数倍统一归一化为 +0.0（符号位为 0）
        foreach (var zeroEquivalent in new[] { 0.0, -0.0, 360.0, -360.0, 720.0, -720.0 })
        {
            var normalizedZero = RoiTransformCore.NormalizeAngleDegrees(zeroEquivalent);
            BitConverter.DoubleToInt64Bits(normalizedZero).Should().Be(0L);
            normalizedZero.Should().Be(PointAlignmentCore.NormalizeAngleDegrees(zeroEquivalent));
            normalizedZero.Should().Be(PointCorrectionCore.NormalizeAngle(zeroEquivalent));
            normalizedZero.Should().Be(PositionCorrectionCore.NormalizeAngle(zeroEquivalent));
        }

        // +180.0、-180.0、±540.0 统一折叠到半开区间左闭端点 -180.0
        foreach (var halfTurn in new[] { -180.0, 180.0, 540.0, -540.0 })
        {
            var normalized = RoiTransformCore.NormalizeAngleDegrees(halfTurn);
            normalized.Should().Be(-180.0);
            normalized.Should().Be(PointAlignmentCore.NormalizeAngleDegrees(halfTurn));
            normalized.Should().Be(PointCorrectionCore.NormalizeAngle(halfTurn));
            normalized.Should().Be(PositionCorrectionCore.NormalizeAngle(halfTurn));
        }

        RoiTransformCore.NormalizeAngleDegrees(270.0).Should().Be(-90.0);
        RoiTransformCore.NormalizeAngleDegrees(-270.0).Should().Be(90.0);

        // IEEE-754 边界与微抖动严格落入 [-180.0, 180.0)
        var boundarySamples = new[]
        {
            Math.BitDecrement(180.0),
            Math.BitIncrement(180.0),
            Math.BitDecrement(-180.0),
            Math.BitIncrement(-180.0),
            -1e-17,
            1e9,
            -1e9
        };
        foreach (var sample in boundarySamples)
        {
            var normalized = RoiTransformCore.NormalizeAngleDegrees(sample);
            normalized.Should().BeGreaterOrEqualTo(-180.0);
            normalized.Should().BeLessThan(180.0);
            normalized.Should().BeApproximately(PointAlignmentCore.NormalizeAngleDegrees(sample), 1e-12);
        }

        double.IsNaN(RoiTransformCore.NormalizeAngleDegrees(double.NaN)).Should().BeTrue();
        double.IsNaN(RoiTransformCore.NormalizeAngleDegrees(double.PositiveInfinity)).Should().BeTrue();
        double.IsNaN(RoiTransformCore.NormalizeAngleDegrees(double.NegativeInfinity)).Should().BeTrue();

        // TryTransformRoi 输出的 Pose.AngleDeg 也严格遵循 [-180, 180)
        var baseRoi = new RoiTransformRect(100, 200, 40, 20);
        RoiTransformCore.TryTransformRoi(baseRoi, new RoiTransformPose(120.0, 210.0, 180.0, 1.0), out var resPos180, out var errPos).Should().BeTrue(errPos);
        RoiTransformCore.TryTransformRoi(baseRoi, new RoiTransformPose(120.0, 210.0, -180.0, 1.0), out var resNeg180, out var errNeg).Should().BeTrue(errNeg);
        resPos180.Pose.AngleDeg.Should().Be(-180.0);
        resNeg180.Pose.AngleDeg.Should().Be(-180.0);
        resPos180.TopLeft.Should().Be(resNeg180.TopLeft);
        resPos180.BottomRight.Should().Be(resNeg180.BottomRight);
    }

    [Fact]
    public void ValidateParameters_AndTryResolveAngleConvention_ShouldSupportValidValuesAndFailClosedOnInvalid()
    {
        var defaultOp = new Operator("roi", OperatorType.RoiTransform, 0, 0);
        RoiTransformCore.ValidateParameters(defaultOp).IsValid.Should().BeTrue();
        RoiTransformCore.TryResolveAngleConvention(defaultOp, out var defaultConv, out var defaultErr).Should().BeTrue(defaultErr);
        defaultConv.Should().Be(RoiTransformAngleConvention.ImageClockwise);

        var prevCulture = CultureInfo.CurrentCulture;
        var prevUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var tr = CultureInfo.GetCultureInfo("tr-TR");
            CultureInfo.CurrentCulture = tr;
            CultureInfo.CurrentUICulture = tr;

            var cwOp = CreateOperator(("angleconvention", " imageclockwise "));
            RoiTransformCore.ValidateParameters(cwOp).IsValid.Should().BeTrue();
            RoiTransformCore.TryResolveAngleConvention(cwOp, out var cwConv, out var cwErr).Should().BeTrue(cwErr);
            cwConv.Should().Be(RoiTransformAngleConvention.ImageClockwise);

            var ccwOp = CreateOperator(("ANGLECONVENTION", "OPENCVCOUNTERCLOCKWISE"));
            RoiTransformCore.ValidateParameters(ccwOp).IsValid.Should().BeTrue();
            RoiTransformCore.TryResolveAngleConvention(ccwOp, out var ccwConv, out var ccwErr).Should().BeTrue(ccwErr);
            ccwConv.Should().Be(RoiTransformAngleConvention.OpenCvCounterClockwise);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
            CultureInfo.CurrentUICulture = prevUiCulture;
        }

        using var jsonDoc = JsonDocument.Parse("\"OpenCvCounterClockwise\"");
        var jsonOp = CreateOperator(("AngleConvention", jsonDoc.RootElement));
        RoiTransformCore.TryResolveAngleConvention(jsonOp, out var jsonConv, out var jsonErr).Should().BeTrue(jsonErr);
        jsonConv.Should().Be(RoiTransformAngleConvention.OpenCvCounterClockwise);

        foreach (var invalid in new object[] { "", "   ", "Clockwise", "Auto", 0, 1, true })
        {
            var invalidOp = CreateOperator(("AngleConvention", invalid));
            RoiTransformCore.ValidateParameters(invalidOp).IsValid.Should().BeFalse($"invalid={invalid}");
            RoiTransformCore.TryResolveAngleConvention(invalidOp, out _, out var err).Should().BeFalse();
            err.Should().Contain("AngleConvention");
        }

        // 未定义强类型枚举值在直接调用 TryTransformRoi 时也必须失败关闭
        RoiTransformCore.TryTransformRoi(
            new RoiTransformRect(0, 0, 10, 10),
            new RoiTransformPose(5.0, 5.0, 0.0, 1.0),
            (RoiTransformAngleConvention)99,
            out _,
            out var badEnumErr).Should().BeFalse();
        badEnumErr.Should().Contain("AngleConvention");
    }

    [Theory]
    [InlineData(20.0, 1.0)]
    [InlineData(-20.0, 1.0)]
    [InlineData(20.0, 1.25)]
    [InlineData(-20.0, 0.85)]
    public void PointAlignmentToRoiTransform_PlusMinus20Degrees_ShouldAlignAllFourCornersWithinSubMicronTolerance(
        double trueAngleDeg,
        double trueScale)
    {
        var baseRoi = new RoiTransformRect(80, 120, 100, 60); // Center = (130, 150)
        var targetCenter = new Position(312.75, 246.5);

        var baseCorners = new List<Position>
        {
            new(baseRoi.X, baseRoi.Y),
            new(baseRoi.X + baseRoi.Width, baseRoi.Y),
            new(baseRoi.X + baseRoi.Width, baseRoi.Y + baseRoi.Height),
            new(baseRoi.X, baseRoi.Y + baseRoi.Height)
        };

        var (sin, cos) = double.SinCosPi(trueAngleDeg / 180.0);
        var targetCorners = baseCorners
            .Select(corner =>
            {
                var dx = corner.X - baseRoi.CenterX;
                var dy = corner.Y - baseRoi.CenterY;
                var x = targetCenter.X + (trueScale * ((dx * cos) - (dy * sin)));
                var y = targetCenter.Y + (trueScale * ((dx * sin) + (dy * cos)));
                return new Position(x, y);
            })
            .ToList();

        // 1. PointAlignment 从基准四角点求解到目标四角点的刚性/相似配准位姿
        var alignOp = new Operator("align", OperatorType.PointAlignment, 0, 0);
        alignOp.AddParameter(new Parameter(Guid.NewGuid(), "OutputUnit", "OutputUnit", string.Empty, "enum", "Pixel"));
        alignOp.AddParameter(new Parameter(
            Guid.NewGuid(),
            "TransformModel",
            "TransformModel",
            string.Empty,
            "enum",
            Math.Abs(trueScale - 1.0) < 1e-12 ? "Rigid" : "Similarity"));

        var alignInputs = new Dictionary<string, object>
        {
            ["CurrentPoints"] = baseCorners,
            ["ReferencePoints"] = targetCorners
        };

        PointAlignmentCore.TryExecute(alignOp, alignInputs, out var alignment, out var alignError).Should().BeTrue(alignError);
        alignment.RotationDeg.Should().BeApproximately(trueAngleDeg, 1e-10);
        alignment.Scale.Should().BeApproximately(trueScale, 1e-10);
        alignment.MaxResidual.Should().BeLessThan(1e-10);

        // 2. 将 PointAlignment 输出的 OffsetX/OffsetY/RotationDeg/Scale 接入默认配置的 RoiTransform
        var matchPayload = new Dictionary<string, object>
        {
            ["CenterX"] = baseRoi.CenterX - alignment.OffsetX,
            ["CenterY"] = baseRoi.CenterY - alignment.OffsetY,
            ["RotationDeg"] = alignment.RotationDeg,
            ["Scale"] = alignment.Scale
        };
        var roiInputs = new Dictionary<string, object>
        {
            ["BaseRoi"] = baseRoi,
            ["Matches"] = matchPayload
        };

        var defaultRoiOp = new Operator("roi", OperatorType.RoiTransform, 0, 0);
        RoiTransformCore.TryExecute(defaultRoiOp, roiInputs, out var roiResult, out var roiError).Should().BeTrue(roiError);
        roiResult.AngleConvention.Should().Be(RoiTransformAngleConvention.ImageClockwise);

        var actualCorners = new[]
        {
            roiResult.TopLeft,
            roiResult.TopRight,
            roiResult.BottomRight,
            roiResult.BottomLeft
        };

        for (var i = 0; i < 4; i++)
        {
            var errTarget = double.Hypot(actualCorners[i].X - targetCorners[i].X, actualCorners[i].Y - targetCorners[i].Y);
            var errAligned = double.Hypot(actualCorners[i].X - alignment.AlignedPoints[i].X, actualCorners[i].Y - alignment.AlignedPoints[i].Y);
            errTarget.Should().BeLessThan(1e-6, $"corner[{i}] must match target within 1e-6 px");
            errAligned.Should().BeLessThan(1e-6, $"corner[{i}] must match PointAlignment.AlignedPoints within 1e-6 px");
        }

        // 3. 显式 OpenCvCounterClockwise 反向约定在 ±20° 下会产生 > 20 px 角点偏差，证明闭环联调强判别力
        var ccwRoiOp = CreateOperator(("AngleConvention", RoiTransformCore.OpenCvCounterClockwiseConventionName));
        RoiTransformCore.TryExecute(ccwRoiOp, roiInputs, out var ccwResult, out var ccwError).Should().BeTrue(ccwError);
        var ccwCorners = new[]
        {
            ccwResult.TopLeft,
            ccwResult.TopRight,
            ccwResult.BottomRight,
            ccwResult.BottomLeft
        };
        var maxCcwError = Enumerable.Range(0, 4)
            .Max(i => double.Hypot(ccwCorners[i].X - targetCorners[i].X, ccwCorners[i].Y - targetCorners[i].Y));
        maxCcwError.Should().BeGreaterThan(20.0);
    }

    [Fact]
    public void TryTransformRoi_OddDimensions_ShouldPreserveExactHalfPixelCenterWithoutBias()
    {
        // 奇数尺寸 31x21，几何中心为 (10 + 15.5, 20 + 10.5) = (25.5, 30.5)
        var oddRoi = new RoiTransformRect(10, 20, 31, 21);

        RoiTransformCore.TryTransformRoi(
            oddRoi,
            new RoiTransformPose(25.5, 30.5, 0.0, 1.0),
            out var idRes,
            out _).Should().BeTrue();
        idRes.SearchRegion.Should().Be(oddRoi);

        RoiTransformCore.TryTransformRoi(
            oddRoi,
            new RoiTransformPose(25.5, 30.5, 90.0, 1.0),
            out var rot90Res,
            out _).Should().BeTrue();
        rot90Res.SearchRegion.Should().Be(new RoiTransformRect(15, 15, 21, 31));
        rot90Res.SearchRegion.CenterX.Should().Be(25.5);
        rot90Res.SearchRegion.CenterY.Should().Be(30.5);

        // 极小正缩放不塌缩为 <= 0
        RoiTransformCore.TryTransformRoi(
            oddRoi,
            new RoiTransformPose(100.0, 200.0, 37.0, 1e-12),
            out var tinyRes,
            out _).Should().BeTrue();
        tinyRes.SearchRegion.Width.Should().BeGreaterOrEqualTo(1);
        tinyRes.SearchRegion.Height.Should().BeGreaterOrEqualTo(1);
    }

    [Fact]
    public void TryTransformRoi_ExtremeCoordinatesOrSpanExceedingInt32_ShouldFailClosedWithoutWraparound()
    {
        var baseRoi = new RoiTransformRect(0, 0, 100, 100);

        // 超出 int32 坐标范围
        RoiTransformCore.TryTransformRoi(
            baseRoi,
            new RoiTransformPose(1e20, 100.0, 0.0, 1.0),
            out _,
            out var errCoord).Should().BeFalse();
        errCoord.Should().Contain("32-bit integer");

        // 超大缩放倍率导致尺寸溢出
        RoiTransformCore.TryTransformRoi(
            baseRoi,
            new RoiTransformPose(0.0, 0.0, 0.0, 1e8),
            out _,
            out var errScale).Should().BeFalse();
        errScale.Should().Contain("32-bit integer");

        // 左右端点各自在 int32 范围内，但宽度 right - left > int.MaxValue（防止有符号减法溢出塌缩为 1）
        RoiTransformCore.TryTransformRoi(
            baseRoi,
            new RoiTransformPose(0.0, 0.0, 0.0, 30_000_000.0), // halfExtent = 1.5e9 -> [-1.5e9, +1.5e9], width = 3e9 > int.MaxValue
            out _,
            out var errSpan).Should().BeFalse();
        errSpan.Should().Contain("32-bit integer");

        // X + Width > int.MaxValue 边界防护
        RoiTransformCore.TryTransformRoi(
            new RoiTransformRect(0, 0, 10, 10),
            new RoiTransformPose(int.MaxValue - 2, 100.0, 0.0, 1.0),
            out _,
            out _).Should().BeFalse();
    }

    [Fact]
    public void TryClampToImageBounds_ShouldClampCrossBorderRoi_AndRejectCompletelyOutOfBoundsRoi()
    {
        // 部分越过左/上负边界与右/下边界
        RoiTransformCore.TryClampToImageBounds(
            new RoiTransformRect(-15, 180, 50, 60),
            imageWidth: 300,
            imageHeight: 220,
            out var clamped,
            out var err).Should().BeTrue(err);
        clamped.Should().Be(new RoiTransformRect(0, 180, 35, 40));

        // 完全位于图像外部 -> 失败关闭拦截全空 ROI
        RoiTransformCore.TryClampToImageBounds(
            new RoiTransformRect(300, 10, 50, 50),
            imageWidth: 300,
            imageHeight: 220,
            out _,
            out var outRightErr).Should().BeFalse();
        outRightErr.Should().Contain("outside image bounds");

        RoiTransformCore.TryClampToImageBounds(
            new RoiTransformRect(-50, 10, 50, 50),
            imageWidth: 300,
            imageHeight: 220,
            out _,
            out _).Should().BeFalse();

        // 非法图像尺寸
        RoiTransformCore.TryClampToImageBounds(
            new RoiTransformRect(0, 0, 10, 10),
            imageWidth: 0,
            imageHeight: 220,
            out _,
            out _).Should().BeFalse();
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("roi", OperatorType.RoiTransform, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "int", value));
        }

        return op;
    }

    private sealed class PureReadOnlyStringDictionary(IDictionary<string, object> source)
        : IReadOnlyDictionary<string, object>
    {
        private readonly ReadOnlyDictionary<string, object> _inner = new(source);

        public object this[string key] => _inner[key];
        public IEnumerable<string> Keys => _inner.Keys;
        public IEnumerable<object> Values => _inner.Values;
        public int Count => _inner.Count;
        public bool ContainsKey(string key) => _inner.ContainsKey(key);
        public bool TryGetValue(string key, out object value) => _inner.TryGetValue(key, out value!);
        public IEnumerator<KeyValuePair<string, object>> GetEnumerator() => _inner.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _inner.GetEnumerator();
    }
}
