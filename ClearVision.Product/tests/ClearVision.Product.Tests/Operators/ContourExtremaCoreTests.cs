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
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ContourExtremaCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareVersion110_CoreGenerationDependency_AndSingleParameterCnfRules()
    {
        var operatorType = typeof(ContourExtremaOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("轮廓极值");
        meta.Version.Should().Be("1.1.0");

        var algorithmInfo = operatorType.GetCustomAttribute<AlgorithmInfoAttribute>(inherit: false);
        algorithmInfo.Should().NotBeNull();
        algorithmInfo!.CoreApi.Should().Contain(nameof(ContourExtremaCore));

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(ContourExtremaCore));

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(4);
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1, "each parameter must declare at most one CNF rule");

        var rulesByParam = rules.ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        rulesByParam["Direction"].SatisfiedByInputPorts.Should().Equal("Direction");
        rulesByParam["ReferencePoint"].SatisfiedByInputPorts.Should().Equal("ReferencePoint");
        rulesByParam["AngleDeg"].IgnoredWhenAll.Should().Equal("Direction!=angle");
        rulesByParam["ReferencePoint"].IgnoredWhenAll.Should().Equal("Direction!=distance");

        var metadata = new OperatorMetadataScanner()
            .Scan()
            .Single(m => m.Type == OperatorType.ContourExtrema);

        metadata.InputPorts.Select(p => p.Name).Should().Equal("Contour", "Direction", "ReferencePoint");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("ExtremaPoints", "MinPoint", "MaxPoint", "Image", "MinValue", "MaxValue");
        metadata.Parameters.Select(p => p.Name).Should().Equal("Direction", "AngleDeg", "ReferencePoint", "RequireMultiplePoints");

        // 非 angle 模式下 AngleDeg 物理隔离；非 distance 模式下 ReferencePoint 物理隔离
        var horizontalStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["Direction"] = "horizontal" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        horizontalStates["AngleDeg"].EffectiveDisabled.Should().BeTrue();
        horizontalStates["AngleDeg"].EffectiveVisible.Should().BeFalse();
        horizontalStates["AngleDeg"].EffectiveIgnored.Should().BeTrue();
        horizontalStates["ReferencePoint"].EffectiveDisabled.Should().BeTrue();
        horizontalStates["ReferencePoint"].EffectiveVisible.Should().BeFalse();
        horizontalStates["ReferencePoint"].EffectiveIgnored.Should().BeTrue();

        // angle 模式下仅激活 AngleDeg
        var angleStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["Direction"] = "angle" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        angleStates["AngleDeg"].EffectiveDisabled.Should().BeFalse();
        angleStates["AngleDeg"].EffectiveVisible.Should().BeTrue();
        angleStates["AngleDeg"].EffectiveIgnored.Should().BeFalse();
        angleStates["ReferencePoint"].EffectiveIgnored.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_ShouldNeverInterceptSatisfiedByInputPortsParameters_AndShouldIsolateInactiveAngleDeg()
    {
        var sut = new ContourExtremaOperator(Substitute.For<ILogger<ContourExtremaOperator>>());

        // Direction 与 ReferencePoint 均声明了 SatisfiedByInputPorts，静态校验严禁拦截
        var opOverridable = CreateOperator(
            ("Direction", "diagonal_xyz"),
            ("ReferencePoint", "malformed_ref_point"),
            ("AngleDeg", "not_a_number"));
        sut.ValidateParameters(opOverridable).IsValid.Should().BeTrue();

        // 非 angle 模式下 AngleDeg 被隐藏隔离，静态校验与运行期均忽略脏值（含 "NaN" / 越界值）
        var opHorizontalDirtyAngle = CreateOperator(
            ("Direction", "horizontal"),
            ("AngleDeg", "NaN"),
            ("ReferencePoint", "still_ignored_in_horizontal"));
        sut.ValidateParameters(opHorizontalDirtyAngle).IsValid.Should().BeTrue();

        // 静态显式处于 angle 模式时，无端口覆盖的非法 AngleDeg（越界或 "NaN"）应被校验拦截
        var opInvalidAngle = CreateOperator(
            ("Direction", "angle"),
            ("AngleDeg", 720.0));
        sut.ValidateParameters(opInvalidAngle).IsValid.Should().BeFalse();

        var opNanAngle = CreateOperator(
            ("Direction", "angle"),
            ("AngleDeg", "Infinity"));
        sut.ValidateParameters(opNanAngle).IsValid.Should().BeFalse();

        // 无端口覆盖的布尔参数 RequireMultiplePoints 非法值应被拦截
        var opInvalidBool = CreateOperator(("RequireMultiplePoints", "not_a_boolean"));
        sut.ValidateParameters(opInvalidBool).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task OperatorExecuteAsync_FailClosedBranches_ShouldReturnExpectedErrorsWithoutNativeMatAllocation()
    {
        var sut = new ContourExtremaOperator(Substitute.For<ILogger<ContourExtremaOperator>>());
        var op = CreateOperator();

        var emptyRes = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Contour"] = Array.Empty<Point2f>()
        });
        emptyRes.IsSuccess.Should().BeFalse();
        emptyRes.ErrorMessage.Should().Contain("at least one point");

        var missingRefRes = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Contour"] = new[] { new Point2f(1f, 1f), new Point2f(4f, 5f) },
            ["Direction"] = "distance"
        });
        missingRefRes.IsSuccess.Should().BeFalse();
        missingRefRes.ErrorMessage.Should().Contain("ReferencePoint");

        var badDirRes = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Contour"] = new[] { new Point2f(1f, 1f), new Point2f(4f, 5f) },
            ["Direction"] = "diagonal_xyz"
        });
        badDirRes.IsSuccess.Should().BeFalse();
        badDirRes.ErrorMessage.Should().Contain("Direction");

        var nanRes = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Contour"] = new[] { new Point2f(1f, 1f), new Point2f(float.PositiveInfinity, 5f) },
            ["Direction"] = "horizontal"
        });
        nanRes.IsSuccess.Should().BeFalse();
        nanRes.ErrorMessage.Should().Contain("non-finite");
    }

    [Theory]
    [InlineData("horizontal", 10f, 30f, 80f, 25f, 10.0, 80.0)]
    [InlineData("X", 10f, 30f, 80f, 25f, 10.0, 80.0)]
    [InlineData("vertical", 35f, 12f, 40f, 90f, 12.0, 90.0)]
    [InlineData("y", 35f, 12f, 40f, 90f, 12.0, 90.0)]
    public void TryExecute_AxialModes_ShouldSupportAliasesAndPortOverride(
        string directionToken,
        float expectedMinX,
        float expectedMinY,
        float expectedMaxX,
        float expectedMaxY,
        double expectedMinVal,
        double expectedMaxVal)
    {
        // 参数配置故意设为非法字符串，但输入端口 Direction 覆盖生效
        var op = CreateOperator(("Direction", "invalid_overridden_by_port"));
        var contour = new[]
        {
            new Point2f(35f, 12f),
            new Point2f(10f, 30f),
            new Point2f(80f, 25f),
            new Point2f(40f, 90f)
        };

        var ok = ContourExtremaCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Contour"] = contour,
                ["Direction"] = $"  {directionToken}  "
            },
            out var res,
            out var plan,
            out var error);

        ok.Should().BeTrue(error);
        res.MinPoint.Should().Be(new Point2f(expectedMinX, expectedMinY));
        res.MaxPoint.Should().Be(new Point2f(expectedMaxX, expectedMaxY));
        res.MinValue.Should().BeApproximately(expectedMinVal, 1e-12);
        res.MaxValue.Should().BeApproximately(expectedMaxVal, 1e-12);
        res.SpanValue.Should().BeApproximately(expectedMaxVal - expectedMinVal, 1e-12);
        res.ExtremaPoints.Should().HaveCount(2);
        plan.Scale.Should().Be(1.0);
    }

    [Fact]
    public void TryExecute_AngleMode_ShouldProjectAccuratelyAndPreventLargeCoordinateCatastrophicCancellation()
    {
        // 在 (1e8, -1e8) 大偏移处沿 45° 方向布置亚像素级间距点集（float 在 1e8 下步长达 8 px 会全部坍缩为同一点，
        // 且未局部中心化的 x*cos45° + y*sin45° 会发生正负 7.07e7 相消损失 27 位尾数）
        const double baseX = 1e8;
        const double baseY = -1e8;
        var (sin45, cos45) = double.SinCosPi(45.0 / 180.0);

        var contour = new[]
        {
            new Position(baseX + (0.00 * cos45), baseY + (0.00 * sin45)),
            new Position(baseX - (0.02 * cos45), baseY - (0.02 * sin45)), // true min (-0.02 px along 45°)
            new Position(baseX + (0.01 * cos45), baseY + (0.01 * sin45)),
            new Position(baseX + (0.05 * cos45), baseY + (0.05 * sin45))  // true max (+0.05 px along 45°)
        };

        var exactSpanFromStoredCoords =
            ((contour[3].X - contour[1].X) * cos45) +
            ((contour[3].Y - contour[1].Y) * sin45);

        var op = CreateOperator(("Direction", "angle"), ("AngleDeg", 45.0));
        var ok = ContourExtremaCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Contour"] = contour },
            out var res,
            out _,
            out var error);

        ok.Should().BeTrue(error);
        res.CanonicalDirection.Should().Be("angle");
        res.MinIndex.Should().Be(1);
        res.MaxIndex.Should().Be(3);
        res.SpanValue.Should().BeApproximately(exactSpanFromStoredCoords, 1e-15);
        res.SpanValue.Should().BeApproximately(0.07, 1e-7);
        res.MinPointExact.Should().Be(new ContourExtremaPoint2D(contour[1].X, contour[1].Y));
        res.MaxPointExact.Should().Be(new ContourExtremaPoint2D(contour[3].X, contour[3].Y));
    }

    [Fact]
    public void TryExecute_DistanceMode_ShouldPreventFloatSquareOverflowAndSupportFallbackReferenceParameter()
    {
        // 1. 验证 1e20f 下不会因 float 平方溢出为 +Infinity
        var op = CreateOperator(("Direction", "distance"));
        var largeFloatContour = new[]
        {
            new Point2f(1e19f, 0f),
            new Point2f(-1.5e20f, 2.0e20f) // hypot(1.5e20, 2.0e20) = 2.5e20 (float 平方将直接溢出 > 3.4e38)
        };

        var okLarge = ContourExtremaCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Contour"] = largeFloatContour,
                ["ReferencePoint"] = new Point2f(0f, 0f)
            },
            out var largeRes,
            out var largePlan,
            out var largeErr);

        okLarge.Should().BeTrue(largeErr);
        double.IsFinite(largeRes.MinValue).Should().BeTrue();
        double.IsFinite(largeRes.MaxValue).Should().BeTrue();
        largeRes.MinIndex.Should().Be(0);
        largeRes.MaxIndex.Should().Be(1);
        largeRes.MaxValue.Should().BeApproximately(2.5e20, 1e13);
        largePlan.Width.Should().BeInRange(ContourExtremaCore.MinCanvasWidth, ContourExtremaCore.MaxCanvasDimension);
        largePlan.Height.Should().BeInRange(ContourExtremaCore.MinCanvasHeight, ContourExtremaCore.MaxCanvasDimension);
        largePlan.ReferenceMarker.Should().NotBeNull();

        // 2. 验证未连 ReferencePoint 端口时支持回退参数字符串 '10.5, 20.5'（且在 de-DE 区域下不发生逗号错乱）
        RunWithCulture("de-DE", () =>
        {
            var opWithFallback = CreateOperator(
                ("Direction", "distance"),
                ("ReferencePoint", "(10.500, 20.500)"));

            var pts = new[]
            {
                new Point2d(10.5, 22.5), // dist = 2.0
                new Point2d(13.5, 24.5)  // dist = 5.0
            };

            ContourExtremaCore.TryExecute(
                    opWithFallback,
                    new Dictionary<string, object> { ["Contour"] = pts },
                    out var fbRes,
                    out _,
                    out var fbErr)
                .Should().BeTrue(fbErr);

            fbRes.MinValue.Should().BeApproximately(2.0, 1e-12);
            fbRes.MaxValue.Should().BeApproximately(5.0, 1e-12);
        });
    }

    [Theory]
    [InlineData("horizontal")]
    [InlineData("vertical")]
    [InlineData("angle")]
    [InlineData("distance")]
    public void TryExecute_SingleFinitePointContour_ShouldSucceedAcrossAllModes_AndDeduplicateExtremaPoints(string direction)
    {
        var op = CreateOperator(("Direction", direction), ("AngleDeg", 37.5));
        var singlePoint = new Point2f(12f, 34f);
        var inputs = new Dictionary<string, object>
        {
            ["Contour"] = new[] { singlePoint }
        };

        if (direction == "distance")
        {
            inputs["ReferencePoint"] = new Point2f(12f, 24f);
        }

        var ok = ContourExtremaCore.TryExecute(op, inputs, out var res, out var plan, out var error);

        ok.Should().BeTrue(error);
        res.MinPoint.Should().Be(singlePoint);
        res.MaxPoint.Should().Be(singlePoint);
        res.MinIndex.Should().Be(0);
        res.MaxIndex.Should().Be(0);
        res.SpanValue.Should().Be(0.0);
        res.ExtremaPoints.Should().BeOfType<List<Point2f>>().Which.Should().ContainSingle().Which.Should().Be(singlePoint);
        plan.SingleContourMarker.Should().NotBeNull();
        plan.ContourSegments.Should().BeEmpty();
    }

    [Fact]
    public void TryExecute_SinglePointContour_WhenRequireMultiplePointsEnabled_ShouldFailClosed()
    {
        var op = CreateOperator(("RequireMultiplePoints", true));
        var ok = ContourExtremaCore.TryExecute(
            op,
            new Dictionary<string, object> { ["Contour"] = new[] { new Point2f(12f, 34f) } },
            out _,
            out _,
            out var error);

        ok.Should().BeFalse();
        error.Should().Contain("at least two points");
    }

    [Fact]
    public void TryExecute_EmptyNullOrMissingContour_ShouldFailWithAtLeastOnePointMessage()
    {
        var op = CreateOperator();

        object?[] emptyPayloads =
        [
            null,
            Array.Empty<Point2f>(),
            Array.Empty<Point>(),
            Array.Empty<Point2d>(),
            Array.Empty<Position>(),
            new List<Point2f>(),
            "[]",
            JsonSerializer.SerializeToElement(Array.Empty<int[]>())
        ];

        foreach (var payload in emptyPayloads)
        {
            var inputs = payload is null
                ? new Dictionary<string, object>()
                : new Dictionary<string, object> { ["Contour"] = payload };

            ContourExtremaCore.TryExecute(op, inputs, out _, out _, out var error).Should().BeFalse();
            error.Should().Contain("at least one point");
        }
    }

    [Theory]
    [InlineData("diagonal_xyz")]
    [InlineData("top_bottom")]
    [InlineData("")]
    [InlineData("   ")]
    public void TryExecute_InvalidDirectionStrings_ShouldFailClosed_NeverSilentlyFallbackToHorizontal(string badDirection)
    {
        var contour = new[] { new Point2f(1f, 2f), new Point2f(5f, 6f) };

        // 1. 通过输入端口传入非法 Direction
        var opDefault = CreateOperator();
        ContourExtremaCore.TryExecute(
                opDefault,
                new Dictionary<string, object>
                {
                    ["Contour"] = contour,
                    ["Direction"] = badDirection
                },
                out _,
                out _,
                out var portErr)
            .Should().BeFalse();
        portErr.Should().Contain("Direction");

        // 2. 通过参数配置传入非法 Direction（未连端口）
        var opBadParam = CreateOperator(("Direction", badDirection));
        ContourExtremaCore.TryExecute(
                opBadParam,
                new Dictionary<string, object> { ["Contour"] = contour },
                out _,
                out _,
                out var paramErr)
            .Should().BeFalse();
        paramErr.Should().Contain("Direction");
    }

    [Fact]
    public void TryExecute_NonFiniteOrMalformedContourAndReferencePoint_ShouldFailClosed()
    {
        var opHorizontal = CreateOperator(("Direction", "horizontal"));

        // 1. Point2f / Point2d / Position / 字典含 NaN 或 Infinity
        object[] nonFiniteContours =
        [
            new[] { new Point2f(1f, 2f), new Point2f(float.NaN, 3f) },
            new[] { new Point2f(1f, float.PositiveInfinity) },
            new[] { new Point2d(1.0, 2.0), new Point2d(double.NegativeInfinity, 4.0) },
            new List<Position> { new(0.0, 0.0), new(double.NaN, 5.0) },
            new object[] { new Dictionary<string, object> { ["X"] = 1.0, ["Y"] = "Infinity" } }
        ];

        foreach (var badContour in nonFiniteContours)
        {
            ContourExtremaCore.TryExecute(
                    opHorizontal,
                    new Dictionary<string, object> { ["Contour"] = badContour },
                    out _,
                    out _,
                    out var nfErr)
                .Should().BeFalse();
            nfErr.Should().Contain("non-finite");
        }

        // 2. Contour 包含 null 元素、bool 元素、Hashtable null 伪造或单点字典误传为轮廓集合
        var hashtableWithNull = new Hashtable { ["X"] = null, ["Y"] = 10.0 };
        object[] malformedContours =
        [
            new object?[] { new Point2f(1f, 2f), null }!,
            new object[] { true, false },
            new object[] { hashtableWithNull },
            new Dictionary<string, object> { ["X"] = 10.0, ["Y"] = 20.0 }, // 单点字典不是点列表
            new object[] { new Dictionary<string, object> { ["X"] = "1,234", ["Y"] = "2.5" } } // 千分位逗号拦截
        ];

        foreach (var malformed in malformedContours)
        {
            ContourExtremaCore.TryExecute(
                    opHorizontal,
                    new Dictionary<string, object> { ["Contour"] = malformed },
                    out _,
                    out _,
                    out _)
                .Should().BeFalse();
        }

        // 3. distance 模式下缺失 ReferencePoint 或 ReferencePoint 含 NaN / Infinity 立即失败关闭
        var opDistance = CreateOperator(("Direction", "distance"));
        var validContour = new[] { new Point2f(1f, 2f), new Point2f(3f, 4f) };

        ContourExtremaCore.TryExecute(
                opDistance,
                new Dictionary<string, object> { ["Contour"] = validContour },
                out _,
                out _,
                out var missingRefErr)
            .Should().BeFalse();
        missingRefErr.Should().Contain("ReferencePoint");

        ContourExtremaCore.TryExecute(
                opDistance,
                new Dictionary<string, object>
                {
                    ["Contour"] = validContour,
                    ["ReferencePoint"] = new Point2d(double.NaN, 0.0)
                },
                out _,
                out _,
                out var nanRefErr)
            .Should().BeFalse();
        nanRefErr.Should().Contain("ReferencePoint").And.Contain("non-finite");
    }

    [Fact]
    public void TryParseContourStrict_ShouldSupportAllSupportedPointCollectionFormatsInDoublePrecision()
    {
        var exactX = 10_000_000.125;
        var exactY = -20_000_000.375;

        object[] multiFormatContours =
        [
            new[] { new Point(10, -20), new Point(30, 40) },
            new List<Point> { new(10, -20), new(30, 40) },
            new[] { new Point2f(10.5f, -20.5f), new Point2f(30.5f, 40.5f) },
            new List<Point2f> { new(10.5f, -20.5f), new(30.5f, 40.5f) },
            new[] { new Point2d(exactX, exactY), new Point2d(30.0, 40.0) },
            new List<Point2d> { new(exactX, exactY), new(30.0, 40.0) },
            new[] { new Position(exactX, exactY), new Position(30.0, 40.0) },
            new List<Position> { new(exactX, exactY), new(30.0, 40.0) },
            new List<Dictionary<string, object>>
            {
                new() { ["x"] = exactX, ["y"] = exactY },
                new() { ["X"] = 30.0, ["Y"] = 40.0 }
            },
            JsonSerializer.SerializeToElement(new[]
            {
                new { X = exactX, Y = exactY },
                new { X = 30.0, Y = 40.0 }
            }),
            "[[10000000.125, -20000000.375], [30.0, 40.0]]"
        ];

        for (var i = 0; i < multiFormatContours.Length; i++)
        {
            ContourExtremaCore.TryParseContourStrict(multiFormatContours[i], out var parsed, out var err)
                .Should().BeTrue($"format index {i} failed: {err}");
            parsed.Should().HaveCount(2);

            if (i >= 4)
            {
                parsed[0].X.Should().Be(exactX);
                parsed[0].Y.Should().Be(exactY);
            }
        }
    }

    [Fact]
    public void TryExecute_CollinearAndEquidistantContours_ShouldBreakTiesDeterministicallyAcrossAllModes()
    {
        // 1. Vertical 共线：Y 均为 10 -> 按 (X, Y, Index) 升序取 Min (X=10)、降序取 Max (X=40)
        var opVertical = CreateOperator(("Direction", "vertical"));
        ContourExtremaCore.TryExecute(
                opVertical,
                new Dictionary<string, object>
                {
                    ["Contour"] = new[] { new Point2f(40f, 10f), new Point2f(10f, 10f), new Point2f(25f, 10f) }
                },
                out var vertRes,
                out _,
                out _)
            .Should().BeTrue();
        vertRes.MinPoint.Should().Be(new Point2f(10f, 10f));
        vertRes.MaxPoint.Should().Be(new Point2f(40f, 10f));

        // 2. Horizontal 共线：X 均为 15 -> 按 (Y, X, Index) 升序取 Min (Y=5)、降序取 Max (Y=60)
        var opHorizontal = CreateOperator(("Direction", "horizontal"));
        ContourExtremaCore.TryExecute(
                opHorizontal,
                new Dictionary<string, object>
                {
                    ["Contour"] = new[] { new Point2f(15f, 60f), new Point2f(15f, 5f), new Point2f(15f, 25f) }
                },
                out var horizRes,
                out _,
                out _)
            .Should().BeTrue();
        horizRes.MinPoint.Should().Be(new Point2f(15f, 5f));
        horizRes.MaxPoint.Should().Be(new Point2f(15f, 60f));

        // 3. Distance 等距圆周（r = 5）-> 按 (X, Y, Index) 升序取 Min (-5, 0)、降序取 Max (4, 3)
        var opDistance = CreateOperator(("Direction", "distance"));
        ContourExtremaCore.TryExecute(
                opDistance,
                new Dictionary<string, object>
                {
                    ["Contour"] = new[]
                    {
                        new Point2d(3.0, -4.0),
                        new Point2d(4.0, 3.0),
                        new Point2d(-5.0, 0.0),
                        new Point2d(3.0, 4.0)
                    },
                    ["ReferencePoint"] = new Position(0.0, 0.0)
                },
                out var distRes,
                out _,
                out _)
            .Should().BeTrue();
        distRes.MinPointExact.Should().Be(new ContourExtremaPoint2D(-5.0, 0.0));
        distRes.MaxPointExact.Should().Be(new ContourExtremaPoint2D(4.0, 3.0));

        // 4. Angle 旋转共线：3 个点均在与 30° 正交的直线上（30° 方向主投影相等），按正交轴 (-sin30°*x + cos30°*y) 确定性决胜
        var (sin30, cos30) = double.SinCosPi(30.0 / 180.0);
        var orthoX = -sin30;
        var orthoY = cos30;
        var rotatedCollinear = new[]
        {
            new Point2d(100.0 + (20.0 * orthoX), 200.0 + (20.0 * orthoY)), // ortho = +20
            new Point2d(100.0 - (15.0 * orthoX), 200.0 - (15.0 * orthoY)), // ortho = -15 (Min)
            new Point2d(100.0 + (5.0 * orthoX), 200.0 + (5.0 * orthoY))    // ortho = +5
        };

        var opAngle = CreateOperator(("Direction", "angle"), ("AngleDeg", 30.0));
        ContourExtremaCore.TryExecute(
                opAngle,
                new Dictionary<string, object> { ["Contour"] = rotatedCollinear },
                out var angleRes,
                out _,
                out _)
            .Should().BeTrue();
        angleRes.MinIndex.Should().Be(1);
        angleRes.MaxIndex.Should().Be(0);
    }

    [Fact]
    public void BuildCanvasPlan_With1e8And1e12ExtremeCoordinates_ShouldAutoDownscaleWithoutOomAndClampWithinSafeFixedPointLimit()
    {
        var op = CreateOperator(("Direction", "distance"));
        var hugeContour = new[]
        {
            new Point2d(-1e8, -5e7),
            new Point2d(1e8, -5e7),
            new Point2d(1e8, 5e7),
            new Point2d(-1e8, 5e7),
            new Point2d(-1e8, -5e7)
        };

        var ok = ContourExtremaCore.TryExecute(
            op,
            new Dictionary<string, object>
            {
                ["Contour"] = hugeContour,
                ["ReferencePoint"] = new Point2d(0.0, 0.0)
            },
            out _,
            out var plan,
            out var error);

        ok.Should().BeTrue(error);
        plan.Scale.Should().BeGreaterThan(0.0).And.BeLessThan(1.0);
        plan.Width.Should().BeInRange(ContourExtremaCore.MinCanvasWidth, ContourExtremaCore.MaxCanvasDimension);
        plan.Height.Should().BeInRange(ContourExtremaCore.MinCanvasHeight, ContourExtremaCore.MaxCanvasDimension);
        plan.ContourSegments.Should().NotBeEmpty();

        foreach (var seg in plan.ContourSegments)
        {
            AssertInCanvasAndFixedPointBounds(seg.StartX, seg.StartY, plan.Width, plan.Height);
            AssertInCanvasAndFixedPointBounds(seg.EndX, seg.EndY, plan.Width, plan.Height);
        }

        AssertInCanvasAndFixedPointBounds(plan.MinMarker.CenterX, plan.MinMarker.CenterY, plan.Width, plan.Height);
        AssertInCanvasAndFixedPointBounds(plan.MaxMarker.CenterX, plan.MaxMarker.CenterY, plan.Width, plan.Height);
        AssertInCanvasAndFixedPointBounds(plan.MinLabelAnchor.X, plan.MinLabelAnchor.Y, plan.Width, plan.Height);
        AssertInCanvasAndFixedPointBounds(plan.MaxLabelAnchor.X, plan.MaxLabelAnchor.Y, plan.Width, plan.Height);
        plan.ReferenceMarker.Should().NotBeNull();
        AssertInCanvasAndFixedPointBounds(plan.ReferenceMarker!.Value.CenterX, plan.ReferenceMarker.Value.CenterY, plan.Width, plan.Height);

        // 单点在 1e12 极端偏移处：跨度为 0，映射不发生 Int32 溢出且画布保持 400x300
        var opSingleHuge = CreateOperator(("Direction", "horizontal"));
        ContourExtremaCore.TryExecute(
                opSingleHuge,
                new Dictionary<string, object> { ["Contour"] = new[] { new Point2d(1e12, -1e12) } },
                out _,
                out var singleHugePlan,
                out var singleHugeErr)
            .Should().BeTrue(singleHugeErr);
        singleHugePlan.Width.Should().Be(400);
        singleHugePlan.Height.Should().Be(300);
        singleHugePlan.SingleContourMarker.Should().NotBeNull();
        AssertInCanvasAndFixedPointBounds(
            singleHugePlan.SingleContourMarker!.Value.CenterX,
            singleHugePlan.SingleContourMarker.Value.CenterY,
            singleHugePlan.Width,
            singleHugePlan.Height);
    }

    [Fact]
    public void TryClipSegmentLiangBarsky_ShouldClipExtremeCoordinatesAndEnforcePlusMinus16384FixedPointLimit()
    {
        // 即使传入超过 ±16384 的视口包络，裁剪器仍强制钳位至 [-16384, 16384] 防 OpenCV XY_SHIFT=16 溢出
        var oversizedViewport = new ContourExtremaViewport(-1e7, -1e7, 1e7, 1e7);
        var ok = ContourExtremaCore.TryClipSegmentLiangBarsky(
            -1e9,
            -5e8,
            1e9,
            5e8,
            oversizedViewport,
            out var clipped);

        ok.Should().BeTrue();
        clipped.StartX.Should().BeInRange(-ContourExtremaCore.SafeFixedPointDrawLimit, ContourExtremaCore.SafeFixedPointDrawLimit);
        clipped.StartY.Should().BeInRange(-ContourExtremaCore.SafeFixedPointDrawLimit, ContourExtremaCore.SafeFixedPointDrawLimit);
        clipped.EndX.Should().BeInRange(-ContourExtremaCore.SafeFixedPointDrawLimit, ContourExtremaCore.SafeFixedPointDrawLimit);
        clipped.EndY.Should().BeInRange(-ContourExtremaCore.SafeFixedPointDrawLimit, ContourExtremaCore.SafeFixedPointDrawLimit);
        clipped.StartX.Should().Be(-16384);
        clipped.EndX.Should().Be(16384);

        // 完全位于视口外的线段应返回 false
        var canvasViewport = ContourExtremaCore.CreateSafeViewport(400, 300);
        ContourExtremaCore.TryClipSegmentLiangBarsky(-500.0, -200.0, -10.0, -200.0, canvasViewport, out _)
            .Should().BeFalse();

        // 非有限端点安全返回 false
        ContourExtremaCore.TryClipSegmentLiangBarsky(double.NaN, 0.0, 100.0, 100.0, canvasViewport, out _)
            .Should().BeFalse();
    }

    private static void AssertInCanvasAndFixedPointBounds(int x, int y, int width, int height)
    {
        x.Should().BeInRange(0, width - 1);
        y.Should().BeInRange(0, height - 1);
        x.Should().BeInRange(-ContourExtremaCore.SafeFixedPointDrawLimit, ContourExtremaCore.SafeFixedPointDrawLimit);
        y.Should().BeInRange(-ContourExtremaCore.SafeFixedPointDrawLimit, ContourExtremaCore.SafeFixedPointDrawLimit);
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("ContourExtrema", OperatorType.ContourExtrema, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value));
        }

        return op;
    }

    private static void RunWithCulture(string cultureName, Action action)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void TryResolveRuntimeSettings_DuplicateDirectionParameters_ShouldFailClosed()
    {
        var op = new Operator("contour_extrema_dup_dir", OperatorType.ContourExtrema, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Direction", "horizontal", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("direction", "vertical", "enum"));

        var runtimeOk = ContourExtremaCore.TryResolveRuntimeSettings(op, null, out _, out var runtimeError);
        var staticOk = ContourExtremaCore.TryValidateStaticParameters(op, out _, out var staticError);

        Assert.False(runtimeOk);
        Assert.NotEmpty(runtimeError);
        Assert.False(staticOk);
        Assert.NotEmpty(staticError);
    }
}
