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
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PointSetToolCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareVersion110_GenerationDependency_OutputPorts_AndSingleParameterCnfRules()
    {
        var operatorClrType = typeof(PointSetToolOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("点集工具");
        meta.CategoryId.Should().Be(OperatorCategoryId.DataProcessing);
        meta.Version.Should().Be("1.1.0");

        var algorithmInfo = operatorClrType.GetCustomAttribute<AlgorithmInfoAttribute>(inherit: false);
        algorithmInfo.Should().NotBeNull();
        algorithmInfo!.CoreApi.Should().Contain(nameof(PointSetToolCore));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(PointSetToolCore));

        var rules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(5);
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1, "each parameter must declare at most one CNF rule");

        var rulesByParam = rules.ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        rulesByParam["SortBy"].DisabledWhenAll.Should().Equal("Operation!=Sort");
        rulesByParam["SortBy"].HiddenWhenAll.Should().Equal("Operation!=Sort");
        rulesByParam["SortBy"].IgnoredWhenAll.Should().Equal("Operation!=Sort");

        foreach (var filterParam in new[] { "FilterMinX", "FilterMinY", "FilterMaxX", "FilterMaxY" })
        {
            rulesByParam[filterParam].DisabledWhenAll.Should().Equal("Operation!=Filter");
            rulesByParam[filterParam].HiddenWhenAll.Should().Equal("Operation!=Filter");
            rulesByParam[filterParam].IgnoredWhenAll.Should().Equal("Operation!=Filter");
        }

        var metadata = new OperatorMetadataScanner()
            .Scan()
            .Single(m => m.Type == OperatorType.PointSetTool);

        metadata.InputPorts.Select(p => p.Name).Should().Equal("Points1", "Points2");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("Points", "Count", "Center", "BoundingBox");
        metadata.Parameters.Select(p => p.Name).Should().Equal(
            "Operation", "SortBy", "FilterMinX", "FilterMinY", "FilterMaxX", "FilterMaxY");

        // Merge 模式下 SortBy 与四个 Filter* 参数均处于禁用/隐藏/忽略态
        var mergeStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["Operation"] = "Merge" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        mergeStates["SortBy"].EffectiveDisabled.Should().BeTrue();
        mergeStates["SortBy"].EffectiveVisible.Should().BeFalse();
        mergeStates["SortBy"].EffectiveIgnored.Should().BeTrue();
        mergeStates["FilterMinX"].EffectiveIgnored.Should().BeTrue();
        mergeStates["FilterMaxY"].EffectiveIgnored.Should().BeTrue();

        // Sort 模式下仅激活 SortBy，隔离 Filter*
        var sortStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["Operation"] = "Sort" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        sortStates["SortBy"].EffectiveDisabled.Should().BeFalse();
        sortStates["SortBy"].EffectiveVisible.Should().BeTrue();
        sortStates["SortBy"].EffectiveIgnored.Should().BeFalse();
        sortStates["FilterMinX"].EffectiveIgnored.Should().BeTrue();
        sortStates["FilterMaxX"].EffectiveIgnored.Should().BeTrue();

        // Filter 模式下仅激活 Filter*，隔离 SortBy
        var filterStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["Operation"] = "Filter" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        filterStates["SortBy"].EffectiveIgnored.Should().BeTrue();
        foreach (var filterParam in new[] { "FilterMinX", "FilterMinY", "FilterMaxX", "FilterMaxY" })
        {
            filterStates[filterParam].EffectiveDisabled.Should().BeFalse();
            filterStates[filterParam].EffectiveVisible.Should().BeTrue();
            filterStates[filterParam].EffectiveIgnored.Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("Merge")]
    [InlineData("ConvexHull")]
    [InlineData("BoundingRect")]
    public void TryResolveParameters_InactiveModes_ShouldPhysicallyIsolateDirtySortByAndInvertedFilterBounds(string activeOp)
    {
        var op = CreateOperator(
            ("Operation", activeOp),
            ("SortBy", "InvalidSortAxis"),
            ("FilterMinX", 500.0),
            ("FilterMaxX", -500.0),
            ("FilterMinY", "NaN"),
            ("FilterMaxY", "1,000"));

        var ok = PointSetToolCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.CanonicalOperation.Should().Be(activeOp);
    }

    [Fact]
    public void TryResolveParameters_SortMode_ShouldIsolateFilterBounds_AndFailClosedOnInvalidSortBy()
    {
        var validSortWithDirtyFilter = CreateOperator(
            ("Operation", "Sort"),
            ("SortBy", "distance"),
            ("FilterMinX", 100.0),
            ("FilterMaxX", -100.0),
            ("FilterMinY", "NaN"),
            ("FilterMaxY", "-Infinity"));

        PointSetToolCore.TryResolveParameters(validSortWithDirtyFilter, out var resolved, out var err)
            .Should().BeTrue(err);
        resolved.Operation.Should().Be(PointSetToolOperation.Sort);
        resolved.SortBy.Should().Be(PointSetToolSortBy.Distance);
        resolved.CanonicalSortBy.Should().Be("Distance");

        foreach (var badSortBy in new object[] { "Angle", "", "   ", true, 123 })
        {
            var invalidSort = CreateOperator(
                ("Operation", "Sort"),
                ("SortBy", badSortBy));
            PointSetToolCore.TryResolveParameters(invalidSort, out _, out var sortError).Should().BeFalse();
            sortError.Should().Contain("SortBy");
        }
    }

    [Fact]
    public void TryResolveParameters_FilterMode_ShouldIsolateInvalidSortBy_AndFailClosedOnInvertedOrMalformedBounds()
    {
        var validFilterWithDirtySort = CreateOperator(
            ("Operation", "Filter"),
            ("SortBy", "NotValidSort"),
            ("FilterMinX", "-12.5"),
            ("FilterMaxX", "25.75"),
            ("FilterMinY", -5.0),
            ("FilterMaxY", -5.0)); // 退化单线区间 Min == Max 合法

        PointSetToolCore.TryResolveParameters(validFilterWithDirtySort, out var resolved, out var err)
            .Should().BeTrue(err);
        resolved.FilterMinX.Should().Be(-12.5);
        resolved.FilterMaxX.Should().Be(25.75);
        resolved.FilterMinY.Should().Be(-5.0);
        resolved.FilterMaxY.Should().Be(-5.0);

        var invertedX = CreateOperator(
            ("Operation", "Filter"),
            ("FilterMinX", 10.0),
            ("FilterMaxX", 9.999999));
        PointSetToolCore.TryResolveParameters(invertedX, out _, out var errX).Should().BeFalse();
        errX.Should().Contain("FilterMinX");

        var invertedY = CreateOperator(
            ("Operation", "Filter"),
            ("FilterMinY", 1.0),
            ("FilterMaxY", -1.0));
        PointSetToolCore.TryResolveParameters(invertedY, out _, out var errY).Should().BeFalse();
        errY.Should().Contain("FilterMinY");

        foreach (var badNumeric in new object[] { "NaN", "Infinity", "-Infinity", "1,234.5", true, "abc" })
        {
            var badOp = CreateOperator(
                ("Operation", "Filter"),
                ("FilterMinX", badNumeric));
            PointSetToolCore.TryResolveParameters(badOp, out _, out _).Should().BeFalse();
        }
    }

    [Fact]
    public void TryExecute_UnderCommaDecimalCulture_ShouldParseInvariantDecimalsAndRejectThousandsSeparators()
    {
        var previousCulture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");

            var op = CreateOperator(
                ("Operation", "Filter"),
                ("FilterMinX", "0.25"),
                ("FilterMaxX", "2.75"),
                ("FilterMinY", "-1.5"),
                ("FilterMaxY", "1.5"));

            var inputs = new Dictionary<string, object>
            {
                ["Points1"] = new object[]
                {
                    new Dictionary<string, object> { ["x"] = "1.25", ["y"] = "-0.5" },
                    new Dictionary<string, object> { ["X"] = "3.5", ["Y"] = "0.0" }
                }
            };

            PointSetToolCore.TryExecute(op, inputs, out var result, out var error).Should().BeTrue(error);
            result.Count.Should().Be(1);
            result.Points.Single().Should().Be(new Position(1.25, -0.5));

            var thousandsOp = CreateOperator(
                ("Operation", "Filter"),
                ("FilterMaxX", "1,000"));
            PointSetToolCore.TryExecute(thousandsOp, inputs, out _, out _).Should().BeFalse();
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void TryParsePointList_ShouldAcceptHeterogeneousFormats_AndFailClosedOnNullCorruptOrNonFiniteItems()
    {
        var legacyHashtable = new Hashtable { ["x"] = 5.5, ["Y"] = -6.25 };
        using var jsonDoc = JsonDocument.Parse("{\"X\": 7.125, \"Y\": 8.875}");

        var mixedPoints = new object[]
        {
            new Position(1.0, 2.0),
            new Point(3, 4),
            new Point2f(1.5f, -2.5f),
            new Point2d(9.25, 10.75),
            new Vector2(-3.5f, 4.25f),
            (11.5, -12.25),
            new[] { 13.0, 14.5 },
            legacyHashtable,
            jsonDoc.RootElement.Clone(),
            new { x = 15.25, Y = -16.5 },
            "17.5, -18.25"
        };

        PointSetToolCore.TryParsePointList(mixedPoints, "Points1", allowEmpty: false, out var parsed, out var error)
            .Should().BeTrue(error);
        parsed.Should().HaveCount(11);
        parsed[0].Should().Be(new PointSetToolPoint2D(1.0, 2.0));
        parsed[5].Should().Be(new PointSetToolPoint2D(11.5, -12.25));
        parsed[7].Should().Be(new PointSetToolPoint2D(5.5, -6.25));
        parsed[9].Should().Be(new PointSetToolPoint2D(15.25, -16.5));
        parsed[10].Should().Be(new PointSetToolPoint2D(17.5, -18.25));

        PointSetToolCore.TryParsePointList(
                "[{\"X\":0.125,\"Y\":-0.375},[1.5,2.5]]",
                "Points1",
                allowEmpty: false,
                out var jsonList,
                out var jsonErr)
            .Should().BeTrue(jsonErr);
        jsonList.Should().Equal(new PointSetToolPoint2D(0.125, -0.375), new PointSetToolPoint2D(1.5, 2.5));

        // 任何 null 元素、不可解析元素、布尔值、千分位字符串或 NaN/±Infinity 必须严格失败关闭，绝不静默丢弃
        object[] badPayloads =
        [
            Array.Empty<Position>(),
            new Dictionary<string, object> { ["X"] = 1.0, ["Y"] = 2.0 }, // 单个字典不是点列表
            new object?[] { new Position(1, 2), null },
            new object[] { new Position(1, 2), "corrupt_point" },
            new object[] { new Position(1, 2), new Position(double.NaN, 0.0) },
            new object[] { new Position(1, 2), new Position(0.0, double.PositiveInfinity) },
            new object[] { new Point2f(float.NegativeInfinity, 1.0f) },
            new object[] { new Dictionary<string, object> { ["X"] = true, ["Y"] = 1.0 } },
            new object[] { new Dictionary<string, object> { ["X"] = "1,234", ["Y"] = "2.0" } },
            new object[] { new[] { 1.0, 2.0, 3.0 } }
        ];

        foreach (var bad in badPayloads)
        {
            PointSetToolCore.TryParsePointList(bad, "Points1", allowEmpty: false, out _, out _).Should().BeFalse();
        }
    }

    [Fact]
    public void TryBuildConvexHull_SubpixelPointSet_ShouldNotCollapseToIntegerAndShouldComputeExactArea()
    {
        // 旧版 (int)Math.Round + Cv2.ConvexHull 会将以下 7 个亚像素点全部舍入到 (0, 0) 并坍缩为单点
        var subpixelPoints = new List<PointSetToolPoint2D>
        {
            new(0.4, 0.4),
            new(0.25, 0.25), // 内部点
            new(0.1, 0.4),
            new(0.25, 0.1),  // 底边共线内点
            new(0.4, 0.1),
            new(0.1, 0.1),
            new(0.4, 0.25)   // 右边共线内点
        };

        PointSetToolCore.TryBuildConvexHull(subpixelPoints, out var hull, out var error).Should().BeTrue(error);

        hull.Should().Equal(
            new PointSetToolPoint2D(0.1, 0.1),
            new PointSetToolPoint2D(0.4, 0.1),
            new PointSetToolPoint2D(0.4, 0.4),
            new PointSetToolPoint2D(0.1, 0.4));

        PointSetToolCore.TryComputePolygonArea(hull, out var area, out var areaErr).Should().BeTrue(areaErr);
        area.Should().BeApproximately(0.09, 1e-15);
    }

    [Fact]
    public void TryBuildConvexHull_LargeWorldCoordinatesAboveInt32Max_ShouldPreserveSubpixelPrecisionWithoutCatastrophicCancellation()
    {
        const double baseX = 1.0e10; // > Int32.MaxValue (2.147e9)
        const double baseY = -2.0e10;

        var points = new List<PointSetToolPoint2D>
        {
            new(baseX + 0.1, baseY + 0.2),
            new(baseX + 3.1, baseY + 0.2),
            new(baseX + 3.1, baseY + 4.2),
            new(baseX + 0.1, baseY + 4.2),
            new(baseX + 1.6, baseY + 0.2), // 底边共线点
            new(baseX + 1.5, baseY + 2.0), // 内部点
            new(baseX + 0.1 + 1e-16, baseY + 0.2) // 重复角点
        };

        var parameters = new PointSetToolParameters(
            PointSetToolOperation.ConvexHull,
            "ConvexHull",
            PointSetToolSortBy.X,
            "X",
            PointSetToolCore.DefaultFilterMin,
            PointSetToolCore.DefaultFilterMin,
            PointSetToolCore.DefaultFilterMax,
            PointSetToolCore.DefaultFilterMax);

        PointSetToolCore.TryExecutePoints(points, in parameters, out var result, out var error).Should().BeTrue(error);

        result.Count.Should().Be(4);
        result.ExactPoints.Should().Equal(
            new PointSetToolPoint2D(baseX + 0.1, baseY + 0.2),
            new PointSetToolPoint2D(baseX + 3.1, baseY + 0.2),
            new PointSetToolPoint2D(baseX + 3.1, baseY + 4.2),
            new PointSetToolPoint2D(baseX + 0.1, baseY + 4.2));

        // 3.0 x 4.0 矩形面积 = 12.0（若未做局部锚点中心化，1e20 级 Shoelace 乘积会灾难性相消归零）
        result.HullArea.Should().NotBeNull();
        result.HullArea!.Value.Should().BeApproximately(12.0, 1e-4);
        result.Center.X.Should().BeApproximately(baseX + 1.6, 1e-5);
        result.Center.Y.Should().BeApproximately(baseY + 2.2, 1e-5);
        result.BoundingBox.MinX.Should().BeApproximately(baseX + 0.1, 1e-5);
        result.BoundingBox.MaxX.Should().BeApproximately(baseX + 3.1, 1e-5);
        result.BoundingBox.Width.Should().BeApproximately(3.0, 1e-5);
        result.BoundingBox.Height.Should().BeApproximately(4.0, 1e-5);
    }

    [Fact]
    public void TryBuildConvexHull_DegenerateAndNearCoincidentCases_ShouldReturnMinimalExactVertices()
    {
        // 1. 单点与全重合点集
        PointSetToolCore.TryBuildConvexHull([new PointSetToolPoint2D(2.5, -3.5)], out var singleHull, out _)
            .Should().BeTrue();
        singleHull.Should().Equal(new PointSetToolPoint2D(2.5, -3.5));

        PointSetToolCore.TryBuildConvexHull(
                [new PointSetToolPoint2D(1.25, 2.5), new PointSetToolPoint2D(1.25, 2.5), new PointSetToolPoint2D(1.25, 2.5)],
                out var dupHull,
                out _)
            .Should().BeTrue();
        dupHull.Should().Equal(new PointSetToolPoint2D(1.25, 2.5));

        // 2. 被同 X 不同 Y 顶点在字典序上隔开的浮点舍入重复角点 (0.1 + 0.2 vs 0.3) + 1000 个共线垂直内点
        var splitNearDuplicates = new List<PointSetToolPoint2D>
        {
            new(0.0, 0.0),
            new(0.3, 0.0),
            new(0.3, 10.0),
            new(0.1 + 0.2, 0.0), // 0.30000000000000004，在字典序上排在 (0.3, 10.0) 之后
            new(0.0, 10.0)
        };
        for (var k = 1; k < 1000; k++)
        {
            splitNearDuplicates.Add(new PointSetToolPoint2D(0.3, k * 0.01));
        }

        PointSetToolCore.TryBuildConvexHull(splitNearDuplicates, out var cleanSquareHull, out _)
            .Should().BeTrue();
        cleanSquareHull.Should().Equal(
            new PointSetToolPoint2D(0.0, 0.0),
            new PointSetToolPoint2D(0.3, 0.0),
            new PointSetToolPoint2D(0.3, 10.0),
            new PointSetToolPoint2D(0.0, 10.0));

        // 3. 大坐标斜向全共线点集：仅保留首尾 2 个极值端点，面积严格为 0
        const double offset = 1.0e10;
        var diagonalCollinear = new List<PointSetToolPoint2D>
        {
            new(offset + 3.0, offset * 2.0 + 3.0),
            new(offset + 0.0, offset * 2.0 + 0.0),
            new(offset + 1.2, offset * 2.0 + 1.2),
            new(offset + 2.4, offset * 2.0 + 2.4)
        };
        PointSetToolCore.TryBuildConvexHull(diagonalCollinear, out var collinearHull, out _)
            .Should().BeTrue();
        collinearHull.Should().Equal(
            new PointSetToolPoint2D(offset + 0.0, offset * 2.0 + 0.0),
            new PointSetToolPoint2D(offset + 3.0, offset * 2.0 + 3.0));
        PointSetToolCore.TryComputePolygonArea(collinearHull, out var collinearArea, out _).Should().BeTrue();
        collinearArea.Should().Be(0.0);
    }

    [Fact]
    public void SortPoints_X_Y_AndDistance_ShouldPreventSquareOverflowUnderflow_AndBreakTiesDeterministically()
    {
        // 旧版 x*x + y*y 在 > 1e155 时全部溢出为 +Infinity，在 < 1e-165 时全部下溢为 0.0
        var extremePoints = new List<PointSetToolPoint2D>
        {
            new(1.7e308, 1.7e308),   // 超过 double.MaxValue 的分级范数 (~2.40e308)
            new(3.0e200, 4.0e200),   // 范数 5.0e200
            new(1.5e308, 1.5e308),   // 超过 double.MaxValue 的分级范数 (~2.12e308)
            new(2.0e-200, 3.0e-200), // 极小范数 ~3.605e-200
            new(1.0e200, 2.0e200),   // 范数 ~2.236e200
            new(1.0e-200, 1.0e-200)  // 极小范数 ~1.414e-200
        };

        var sortedExtreme = PointSetToolCore.SortPoints(extremePoints, PointSetToolSortBy.Distance);
        sortedExtreme.Should().Equal(
            new PointSetToolPoint2D(1.0e-200, 1.0e-200),
            new PointSetToolPoint2D(2.0e-200, 3.0e-200),
            new PointSetToolPoint2D(1.0e200, 2.0e200),
            new PointSetToolPoint2D(3.0e200, 4.0e200),
            new PointSetToolPoint2D(1.5e308, 1.5e308),
            new PointSetToolPoint2D(1.7e308, 1.7e308));

        // 相同距离 (r = 5) 按 X -> Y -> OriginalIndex 确定性破平局
        var equidistant = new List<PointSetToolPoint2D>
        {
            new(3.0, 4.0),
            new(0.0, -5.0),
            new(-3.0, 4.0),
            new(-3.0, -4.0),
            new(-4.0, 3.0)
        };

        var sortedEquidistant = PointSetToolCore.SortPoints(equidistant, PointSetToolSortBy.Distance);
        sortedEquidistant.Should().Equal(
            new PointSetToolPoint2D(-4.0, 3.0),
            new PointSetToolPoint2D(-3.0, -4.0),
            new PointSetToolPoint2D(-3.0, 4.0),
            new PointSetToolPoint2D(0.0, -5.0),
            new PointSetToolPoint2D(3.0, 4.0));

        // X 排序次级 Y 破平局、Y 排序次级 X 破平局及 -0.0 归一化
        var axisTies = new List<PointSetToolPoint2D>
        {
            new(-0.0, 2.0),
            new(0.0, -1.0),
            new(-1.0, 2.0)
        };
        PointSetToolCore.SortPoints(axisTies, PointSetToolSortBy.X).Should().Equal(
            new PointSetToolPoint2D(-1.0, 2.0),
            new PointSetToolPoint2D(0.0, -1.0),
            new PointSetToolPoint2D(0.0, 2.0));
        PointSetToolCore.SortPoints(axisTies, PointSetToolSortBy.Y).Should().Equal(
            new PointSetToolPoint2D(0.0, -1.0),
            new PointSetToolPoint2D(-1.0, 2.0),
            new PointSetToolPoint2D(0.0, 2.0));
    }

    [Fact]
    public void TryComputeCentroid_LargeOffsetCluster_ShouldPreserveSubpixelMeanViaAnchorCompensatedSummation()
    {
        const double anchorX = 1.0e12;
        const double anchorY = -1.0e12;
        var cluster = Enumerable.Range(0, 1001)
            .Select(i => new PointSetToolPoint2D(anchorX + (i * 0.001), anchorY - (i * 0.002)))
            .ToList();

        PointSetToolCore.TryComputeCentroid(cluster, out var center, out var error).Should().BeTrue(error);
        center.X.Should().BeApproximately(anchorX + 0.5, 1e-4);
        center.Y.Should().BeApproximately(anchorY - 1.0, 1e-4);
    }

    [Fact]
    public void BoundingRectAndBoundingBox_ShouldPreserveExactSubpixelAndLargeDoubleBounds_AndReturnEmptyForCollinearSubpixelLine()
    {
        // 亚像素水平共线点集：旧版 Floor(0.5)=0, Ceiling(0.5)=1 会伪造 Height=1 的矩形；新版精确识别 Height == 0 返回空点集
        var subpixelCollinear = new List<PointSetToolPoint2D>
        {
            new(0.25, 0.5),
            new(1.75, 0.5)
        };
        var rectParams = new PointSetToolParameters(
            PointSetToolOperation.BoundingRect,
            "BoundingRect",
            PointSetToolSortBy.X,
            "X",
            PointSetToolCore.DefaultFilterMin,
            PointSetToolCore.DefaultFilterMin,
            PointSetToolCore.DefaultFilterMax,
            PointSetToolCore.DefaultFilterMax);

        PointSetToolCore.TryExecutePoints(subpixelCollinear, in rectParams, out var degenerateRes, out var err1)
            .Should().BeTrue(err1);
        degenerateRes.Count.Should().Be(0);
        degenerateRes.Points.Should().BeEmpty();
        degenerateRes.Center.Should().Be(new Position(0.0, 0.0));
        degenerateRes.HullArea.Should().Be(0.0);

        // 超大坐标 + 亚像素跨度外接矩形
        var largePoints = new List<PointSetToolPoint2D>
        {
            new(5.0e9 + 0.25, -8.0e9 + 1.5),
            new(5.0e9 + 10.75, -8.0e9 + 5.5),
            new(5.0e9 + 4.0, -8.0e9 + 3.0)
        };
        PointSetToolCore.TryExecutePoints(largePoints, in rectParams, out var rectRes, out var err2)
            .Should().BeTrue(err2);
        rectRes.Count.Should().Be(4);
        rectRes.HullArea.Should().NotBeNull();
        rectRes.HullArea!.Value.Should().BeApproximately(10.5 * 4.0, 1e-4);
        var bboxDict = rectRes.BoundingBox.ToDictionary();
        Convert.ToDouble(bboxDict["X"], CultureInfo.InvariantCulture).Should().BeApproximately(5.0e9 + 0.25, 1e-5);
        Convert.ToDouble(bboxDict["Y"], CultureInfo.InvariantCulture).Should().BeApproximately(-8.0e9 + 1.5, 1e-5);
        Convert.ToDouble(bboxDict["Width"], CultureInfo.InvariantCulture).Should().BeApproximately(10.5, 1e-5);
        Convert.ToDouble(bboxDict["Height"], CultureInfo.InvariantCulture).Should().BeApproximately(4.0, 1e-5);
        Convert.ToDouble(bboxDict["MaxX"], CultureInfo.InvariantCulture).Should().BeApproximately(5.0e9 + 10.75, 1e-5);
        Convert.ToDouble(bboxDict["MaxY"], CultureInfo.InvariantCulture).Should().BeApproximately(-8.0e9 + 5.5, 1e-5);
    }

    [Fact]
    public void ConvexHullAndPolygonArea_AtTinyAndLargeScales_ShouldPreserveVerticesAndAvoidIntermediateOverflow()
    {
        var tinyTriangle = new List<PointSetToolPoint2D>
        {
            new(0.0, 0.0),
            new(1e-165, 0.0),
            new(0.0, 1e-165)
        };
        var hullParams = new PointSetToolParameters(
            PointSetToolOperation.ConvexHull,
            "ConvexHull",
            PointSetToolSortBy.X,
            "X",
            PointSetToolCore.DefaultFilterMin,
            PointSetToolCore.DefaultFilterMin,
            PointSetToolCore.DefaultFilterMax,
            PointSetToolCore.DefaultFilterMax);

        PointSetToolCore.TryExecutePoints(tinyTriangle, in hullParams, out var tinyHullRes, out var tinyErr)
            .Should().BeTrue(tinyErr);
        tinyHullRes.Count.Should().Be(3);

        // 1.5e154 right triangle has true area 1.125e308 < double.MaxValue, while unscaled dx1 * dy2 = 2.25e308 overflows
        var largeTriangle = new List<PointSetToolPoint2D>
        {
            new(0.0, 0.0),
            new(1.5e154, 0.0),
            new(0.0, 1.5e154)
        };
        PointSetToolCore.TryComputePolygonArea(largeTriangle, out var largeArea, out var areaErr)
            .Should().BeTrue(areaErr);
        largeArea.Should().BeApproximately(1.125e308, 1e295);

        // 1e-160 square has representable subnormal area 1e-320 without intermediate product underflow
        var tinySquare = new List<PointSetToolPoint2D>
        {
            new(0.0, 0.0),
            new(1e-160, 0.0),
            new(1e-160, 1e-160),
            new(0.0, 1e-160)
        };
        PointSetToolCore.TryComputePolygonArea(tinySquare, out var tinyArea, out var tinyAreaErr)
            .Should().BeTrue(tinyAreaErr);
        tinyArea.Should().BeGreaterThan(0.0);
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("PointSetTool", OperatorType.PointSetTool, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value!));
        }

        return op;
    }
}
