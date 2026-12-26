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
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class MeasureDistanceCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareSingleCnfRules_SatisfiedByInputPorts_AndInfrastructureClassDependencies()
    {
        var operatorClrType = typeof(MeasureDistanceOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("测量");
        meta.CategoryId.Should().Be(OperatorCategoryId.Measurement);
        meta.Version.Should().Be("1.1.0");

        var contractProviderAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractProviderAttr.Should().NotBeNull();
        contractProviderAttr!.ProviderType.Should().Be(typeof(MeasureDistanceImageContractProvider));

        var dependencyTypes = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();

        dependencyTypes.Should().Contain(
        [
            typeof(MeasureDistanceCore),
            typeof(MeasureDistanceImageContractProvider),
            typeof(MeasurementGeometryHelper),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);
        dependencyTypes.Should().OnlyContain(t =>
            t != null &&
            t.IsClass &&
            t.Assembly == typeof(MeasureDistanceOperator).Assembly);

        var rules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(8);
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1, "each parameter may declare at most one CNF rule");

        var rulesByParam = rules.ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        rulesByParam["X1"].SatisfiedByInputPorts.Should().Equal("PointA");
        rulesByParam["Y1"].SatisfiedByInputPorts.Should().Equal("PointA");
        rulesByParam["X2"].SatisfiedByInputPorts.Should().Equal("PointB");
        rulesByParam["Y2"].SatisfiedByInputPorts.Should().Equal("PointB");

        var metadata = new OperatorFactory().GetMetadata(OperatorType.Measurement)!;
        metadata.InputPorts.Select(p => p.Name).Should().Equal("Image", "PointA", "PointB", "PointC", "Line1", "Line2");
        metadata.Parameters.Select(p => p.Name).Should().Equal(
            "X1", "Y1", "X2", "Y2", "MeasureType", "DistanceModel", "ParallelThreshold", "AngleUnit");

        foreach (var pointMode in new[] { "PointToPoint", "Horizontal", "Vertical" })
        {
            var states = ResolveStateMap(metadata, pointMode);
            states["X1"].EffectiveDisabled.Should().BeFalse();
            states["Y1"].EffectiveDisabled.Should().BeFalse();
            states["X2"].EffectiveDisabled.Should().BeFalse();
            states["Y2"].EffectiveDisabled.Should().BeFalse();
            states["DistanceModel"].EffectiveIgnored.Should().BeTrue();
            states["ParallelThreshold"].EffectiveIgnored.Should().BeTrue();
            states["AngleUnit"].EffectiveIgnored.Should().BeTrue();
        }

        var pointToLineStates = ResolveStateMap(metadata, "PointToLine");
        pointToLineStates["X1"].EffectiveIgnored.Should().BeTrue();
        pointToLineStates["DistanceModel"].EffectiveDisabled.Should().BeFalse();
        pointToLineStates["ParallelThreshold"].EffectiveIgnored.Should().BeTrue();
        pointToLineStates["AngleUnit"].EffectiveIgnored.Should().BeTrue();

        var lineToLineStates = ResolveStateMap(metadata, "LineToLine");
        lineToLineStates["X1"].EffectiveIgnored.Should().BeTrue();
        lineToLineStates["DistanceModel"].EffectiveDisabled.Should().BeFalse();
        lineToLineStates["ParallelThreshold"].EffectiveDisabled.Should().BeFalse();
        lineToLineStates["AngleUnit"].EffectiveIgnored.Should().BeTrue();

        var angleStates = ResolveStateMap(metadata, "ThreePointAngle");
        angleStates["X1"].EffectiveIgnored.Should().BeTrue();
        angleStates["DistanceModel"].EffectiveIgnored.Should().BeTrue();
        angleStates["ParallelThreshold"].EffectiveIgnored.Should().BeTrue();
        angleStates["AngleUnit"].EffectiveDisabled.Should().BeFalse();
    }

    [Fact]
    public void ImageContractProvider_ShouldExposeExact28Variants_WithoutUnknownOrMinMax()
    {
        var provider = new MeasureDistanceImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.Measurement, ["Image"], OperatorLifecycle.Stable);

        var contract = contracts.Should().ContainSingle().Subject;
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NativeDepths.Should().Equal("CV_8U");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);
        contract.Variants.GroupBy(v => (v.Mode, v.Depth, v.Channels))
            .Should().OnlyContain(g => g.Count() == 1);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Select(v => v.Depth).Distinct().OrderBy(d => d, StringComparer.Ordinal)
            .Should().Equal(contract.SupportedDepths.OrderBy(d => d, StringComparer.Ordinal));
        allowed.Select(v => v.Channels).Distinct().OrderBy(c => c)
            .Should().Equal(contract.SupportedChannels.OrderBy(c => c));

        contract.Variants.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v => v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite);

        contract.Variants.Where(v => v.Verification == ImageContractVerification.VerifiedConversion)
            .Should().OnlyContain(v =>
                !string.IsNullOrWhiteSpace(v.ConversionPolicy) &&
                !string.IsNullOrWhiteSpace(v.OutputDepthPolicy) &&
                !string.IsNullOrWhiteSpace(v.DynamicRangePolicy) &&
                !string.IsNullOrWhiteSpace(v.FailureCode));
    }

    [Fact]
    public void ValidateParameters_ShouldNotBlockSatisfiedByInputPortsCoordinates_AndShouldPhysicallyIsolateInactiveModeParams()
    {
        var sut = CreateOperatorExecutor();

        // X1..Y2 声明了 SatisfiedByInputPorts，且非活跃子参数在 PointToPoint 模式下必须彻底物理隔离
        var pointModeWithDirtyInactiveAndFallback = CreateOperator(
            ("MeasureType", "PointToPoint"),
            ("X1", "unwired_placeholder"),
            ("Y1", "NaN"),
            ("X2", true),
            ("Y2", "1,000"),
            ("DistanceModel", "InvalidModel"),
            ("ParallelThreshold", 999.0),
            ("AngleUnit", "InvalidUnit"));
        sut.ValidateParameters(pointModeWithDirtyInactiveAndFallback).IsValid.Should().BeTrue();

        // PointToLine 仅校验 DistanceModel，物理隔离 X1..Y2、ParallelThreshold、AngleUnit
        var pointToLineWithDirtyInactive = CreateOperator(
            ("MeasureType", "PointToLine"),
            ("DistanceModel", "InfiniteLine"),
            ("X1", "NaN"),
            ("ParallelThreshold", -100.0),
            ("AngleUnit", "Gradian"));
        sut.ValidateParameters(pointToLineWithDirtyInactive).IsValid.Should().BeTrue();

        // LineToLine 仅校验 DistanceModel 与 ParallelThreshold，物理隔离 X1..Y2 与 AngleUnit
        var lineToLineWithDirtyAngleUnit = CreateOperator(
            ("MeasureType", "LineToLine"),
            ("DistanceModel", "Segment"),
            ("ParallelThreshold", "15.5"),
            ("X1", "garbage"),
            ("AngleUnit", "Gradian"));
        sut.ValidateParameters(lineToLineWithDirtyAngleUnit).IsValid.Should().BeTrue();

        // ThreePointAngle 仅校验 AngleUnit，物理隔离 X1..Y2、DistanceModel、ParallelThreshold
        var angleModeWithDirtyLineParams = CreateOperator(
            ("MeasureType", "ThreePointAngle"),
            ("AngleUnit", "Radian"),
            ("DistanceModel", "BrokenModel"),
            ("ParallelThreshold", "Infinity"));
        sut.ValidateParameters(angleModeWithDirtyLineParams).IsValid.Should().BeTrue();

        // 活跃模式下的非法参数严格拦截
        sut.ValidateParameters(CreateOperator(("MeasureType", "CircleToCircle"))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("MeasureType", 123))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("MeasureType", "PointToLine"), ("DistanceModel", "Ray"))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("MeasureType", "LineToLine"), ("ParallelThreshold", -0.01))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("MeasureType", "LineToLine"), ("ParallelThreshold", 45.01))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("MeasureType", "LineToLine"), ("ParallelThreshold", "1,5"))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("MeasureType", "LineToLine"), ("ParallelThreshold", true))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("MeasureType", "LineToLine"), ("ParallelThreshold", "NaN"))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("MeasureType", "LineToLine"), ("ParallelThreshold", "-Infinity"))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("MeasureType", "ThreePointAngle"), ("AngleUnit", "Grad"))).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("PointToPoint|点到点", "PointToPoint")]
    [InlineData("Horizontal|水平距离", "Horizontal")]
    [InlineData("Vertical|垂直距离", "Vertical")]
    [InlineData("PointToLine|点到线", "PointToLine")]
    [InlineData("LineToLine|线到线", "LineToLine")]
    [InlineData("ThreePointAngle|三点角度", "ThreePointAngle")]
    public void EnumOptionTokens_ShouldCanonicalizeCleanly(string rawToken, string expectedCanonical)
    {
        MeasureDistanceCore.TryParseMeasureMode(rawToken, out _, out var canonical).Should().BeTrue();
        canonical.Should().Be(expectedCanonical);
    }

    [Fact]
    public async Task DuplicateParametersOrAmbiguousInputKeys_ShouldFailClosed()
    {
        var sut = CreateOperatorExecutor();

        var duplicateParamOp = CreateOperator(("MeasureType", "PointToPoint"), ("measuretype", "Horizontal"));
        sut.ValidateParameters(duplicateParamOp).IsValid.Should().BeFalse();

        var caseSensitiveInputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["PointA"] = new Position(0, 0),
            ["pointa"] = new Position(1, 1),
            ["PointB"] = new Position(3, 4)
        };
        var result = await sut.ExecuteAsync(CreateOperator(("MeasureType", "PointToPoint")), caseSensitiveInputs);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Ambiguous duplicate input keys");
    }

    [Fact]
    public async Task PortInputs_ShouldOverrideFallbackParameters_AndFailClosedOnMalformedNullOrPartialPorts()
    {
        var sut = CreateOperatorExecutor();

        // 显式连入有效 PointA/PointB 时，即使 X1..Y2 含脏值亦不会阻断测量
        var opDirtyFallback = CreateOperator(
            ("MeasureType", "Vertical"),
            ("X1", "broken"),
            ("Y1", "NaN"),
            ("X2", 0),
            ("Y2", 0));

        var okResult = await sut.ExecuteAsync(opDirtyFallback, new Dictionary<string, object>
        {
            ["PointA"] = new Position(12.5, 10.25),
            ["PointB"] = new Position(99.0, 42.75)
        });
        okResult.IsSuccess.Should().BeTrue(okResult.ErrorMessage);
        Convert.ToDouble(okResult.OutputData!["Distance"]).Should().BeApproximately(32.5, 1e-12);
        Convert.ToDouble(okResult.OutputData["X2"]).Should().BeApproximately(12.5, 1e-12);
        Convert.ToDouble(okResult.OutputData["DeltaX"]).Should().Be(0.0);
        Convert.ToDouble(okResult.OutputData["DeltaY"]).Should().BeApproximately(32.5, 1e-12);

        // 显式连入非法/非有限/部分缺失端口时必须直接失败关闭，严禁静默回退到 X1..Y2（即使 hasValidImage = true）
        var opValidFallback = CreateOperator(
            ("MeasureType", "PointToPoint"),
            ("X1", 0),
            ("Y1", 0),
            ("X2", 100),
            ("Y2", 100));

        MeasureDistanceCore.TryMeasure(
            opValidFallback,
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(double.NaN, 10.0),
                ["PointB"] = new Position(20.0, 30.0)
            },
            hasValidImage: true,
            out _,
            out var nanError).Should().BeFalse();
        nanError.Should().Contain("[DegenerateGeometry]");

        MeasureDistanceCore.TryMeasure(
            opValidFallback,
            new Dictionary<string, object>
            {
                ["PointA"] = "invalid_point_payload",
                ["PointB"] = new Position(20.0, 30.0)
            },
            hasValidImage: true,
            out _,
            out var malformedError).Should().BeFalse();
        malformedError.Should().Contain("PointA");

        MeasureDistanceCore.TryMeasure(
            opValidFallback,
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(10.0, 20.0)
            },
            hasValidImage: true,
            out _,
            out var partialPortError).Should().BeFalse();
        partialPortError.Should().Contain("PointA").And.Contain("PointB");

        // 未连入点端口且有有效图像时，严格解析 X1..Y2；非法回退参数在运行期失败关闭
        MeasureDistanceCore.TryMeasure(
            opValidFallback,
            new Dictionary<string, object>(),
            hasValidImage: true,
            out var fallbackResult,
            out var fallbackError).Should().BeTrue(fallbackError);
        fallbackResult.UsedPortInputs.Should().BeFalse();
        fallbackResult.Distance.Should().BeApproximately(Math.Sqrt(20000.0), 1e-12);

        var opBadX1 = CreateOperator(("MeasureType", "PointToPoint"), ("X1", "1,000"), ("Y1", 0), ("X2", 10), ("Y2", 10));
        MeasureDistanceCore.TryMeasure(opBadX1, new Dictionary<string, object>(), hasValidImage: true, out _, out var badX1Error)
            .Should().BeFalse();
        badX1Error.Should().Contain("X1");
    }

    [Fact]
    public void MultiFormatParsing_UnderCommaDecimalCulture_ShouldRemainInvariantAndRejectInvalidPayloads()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            using var ptJsonObj = JsonDocument.Parse("{\"x\": 12.25, \"y\": -34.5}");
            using var ptJsonArr = JsonDocument.Parse("[12.25, -34.5]");
            var pointCandidates = new object[]
            {
                new Position(12.25, -34.5),
                new Point2d(12.25, -34.5),
                new Point2f(12.25f, -34.5f),
                new Vector2(12.25f, -34.5f),
                (12.25, -34.5),
                Tuple.Create(12.25, -34.5),
                "(12.25, -34.5)",
                "[12.25, -34.5]",
                "{\"X\": 12.25, \"Y\": -34.5}",
                ptJsonObj.RootElement,
                ptJsonArr.RootElement,
                new Dictionary<string, object> { ["X"] = "12.25", ["Y"] = -34.5m },
                new double[] { 12.25, -34.5 }
            };

            foreach (var candidate in pointCandidates)
            {
                MeasureDistanceCore.TryParsePointStrict(
                    candidate,
                    "PointA",
                    useAnglePointSigmaPolicy: false,
                    out var parsed,
                    out _,
                    out var err).Should().BeTrue($"candidate {candidate.GetType().Name} failed: {err}");
                parsed.X.Should().BeApproximately(12.25, 1e-6);
                parsed.Y.Should().BeApproximately(-34.5, 1e-6);
            }

            // Hashtable 空值不得伪造 0.0；布尔值、嵌套括号、千分位与非有限字符串均须拒绝
            var nullXTable = new Hashtable { ["X"] = null, ["Y"] = 5.0 };
            MeasureDistanceCore.TryParsePointStrict(nullXTable, "PointA", false, out _, out _, out _).Should().BeFalse();
            MeasureDistanceCore.TryParsePointStrict(true, "PointA", false, out _, out _, out _).Should().BeFalse();
            MeasureDistanceCore.TryParsePointStrict("((1, 2))", "PointA", false, out _, out _, out _).Should().BeFalse();
            MeasureDistanceCore.TryParsePointStrict("(1,25, 3,50)", "PointA", false, out _, out _, out _).Should().BeFalse();
            MeasureDistanceCore.TryParsePointStrict("(NaN, 1.0)", "PointA", false, out _, out _, out var nanPtErr).Should().BeFalse();
            nanPtErr.Should().Contain("[DegenerateGeometry]");

            // 多格式双精度直线解析（不窄化 float）与跨族冲突键拦截
            using var lineJson = JsonDocument.Parse("{\"StartX\": 100000000.125, \"StartY\": 0.0, \"EndX\": 100000020.125, \"EndY\": 0.0}");
            MeasureDistanceCore.TryParseLineStrict(lineJson.RootElement, "Line1", out var exactLine, out _, out var lineErr)
                .Should().BeTrue(lineErr);
            exactLine.StartX.Should().Be(100000000.125);
            exactLine.EndX.Should().Be(100000020.125);

            MeasureDistanceCore.TryParseLineStrict("[0.25, 1.5, 10.25, 1.5]", "Line1", out var jsonArrLine, out _, out _)
                .Should().BeTrue();
            jsonArrLine.Length.Should().BeApproximately(10.0, 1e-12);

            var nestedEndpointsDict = new Dictionary<string, object>
            {
                ["P1"] = new Position(1.5, 2.5),
                ["P2"] = new Position(11.5, 2.5)
            };
            MeasureDistanceCore.TryParseLineStrict(nestedEndpointsDict, "Line1", out var nestedLine, out _, out _)
                .Should().BeTrue();
            nestedLine.Length.Should().BeApproximately(10.0, 1e-12);

            var conflictingLineDict = new Dictionary<string, object>
            {
                ["StartX"] = 0.0,
                ["StartY"] = 0.0,
                ["EndX"] = 10.0,
                ["EndY"] = 0.0,
                ["X1"] = 99.0
            };
            MeasureDistanceCore.TryParseLineStrict(conflictingLineDict, "Line1", out _, out _, out var conflictErr)
                .Should().BeFalse();
            conflictErr.Should().Contain("conflicting");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public async Task LargeCoordinatePrecision_1e8Offset_ShouldEliminateCatastrophicCancellationAcrossAllSixModes()
    {
        const double offset = 1.0e8;
        var sut = CreateOperatorExecutor();

        // 1. PointToPoint 大坐标偏移：距离与解析不确定度严格平移不变
        var p2pOrigin = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "PointToPoint")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(0.25, 0.5),
                ["PointB"] = new Position(3.25, 4.5)
            });
        var p2pShifted = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "PointToPoint")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(offset + 0.25, -offset + 0.5),
                ["PointB"] = new Position(offset + 3.25, -offset + 4.5)
            });

        p2pShifted.IsSuccess.Should().BeTrue(p2pShifted.ErrorMessage);
        Convert.ToDouble(p2pShifted.OutputData!["Distance"]).Should().BeApproximately(5.0, 1e-9);
        Convert.ToDouble(p2pShifted.OutputData["UncertaintyPx"])
            .Should().BeApproximately(Convert.ToDouble(p2pOrigin.OutputData!["UncertaintyPx"]), 1e-12);

        // 2. PointToLine 大坐标双精度字典输入（无 float 窄化、无全局叉积抵消）
        var ptlShifted = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "PointToLine"), ("DistanceModel", "InfiniteLine")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(offset + 35.5, offset + 8.25),
                ["Line1"] = new Dictionary<string, object>
                {
                    ["StartX"] = offset + 0.0,
                    ["StartY"] = offset + 0.0,
                    ["EndX"] = offset + 20.0,
                    ["EndY"] = offset + 0.0
                }
            });
        ptlShifted.IsSuccess.Should().BeTrue(ptlShifted.ErrorMessage);
        Convert.ToDouble(ptlShifted.OutputData!["Distance"]).Should().BeApproximately(8.25, 1e-8);
        ((Position)ptlShifted.OutputData["FootPoint"]).X.Should().BeApproximately(offset + 35.5, 1e-7);
        ((Position)ptlShifted.OutputData["FootPoint"]).Y.Should().BeApproximately(offset, 1e-8);
        Convert.ToDouble(ptlShifted.OutputData["DeltaX"]).Should().BeApproximately(0.0, 1e-9);
        Convert.ToDouble(ptlShifted.OutputData["DeltaY"]).Should().BeApproximately(-8.25, 1e-8);

        // 3. LineToLine 大坐标平行微间距（0.125 px）与交换对称性
        var line1Dict = new Dictionary<string, object>
        {
            ["StartX"] = offset,
            ["StartY"] = -offset,
            ["EndX"] = offset + 50.0,
            ["EndY"] = -offset
        };
        var line2Dict = new Dictionary<string, object>
        {
            ["StartX"] = offset,
            ["StartY"] = -offset + 0.125,
            ["EndX"] = offset + 50.0,
            ["EndY"] = -offset + 0.125
        };

        var ltlForward = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "LineToLine"), ("DistanceModel", "InfiniteLine"), ("ParallelThreshold", 2.0)),
            new Dictionary<string, object> { ["Line1"] = line1Dict, ["Line2"] = line2Dict });
        var ltlSwapped = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "LineToLine"), ("DistanceModel", "InfiniteLine"), ("ParallelThreshold", 2.0)),
            new Dictionary<string, object> { ["Line1"] = line2Dict, ["Line2"] = line1Dict });

        ltlForward.IsSuccess.Should().BeTrue(ltlForward.ErrorMessage);
        ltlSwapped.IsSuccess.Should().BeTrue(ltlSwapped.ErrorMessage);
        Convert.ToDouble(ltlForward.OutputData!["Distance"]).Should().BeApproximately(0.125, 1e-8);
        Convert.ToDouble(ltlForward.OutputData["Distance"])
            .Should().BeApproximately(Convert.ToDouble(ltlSwapped.OutputData!["Distance"]), 1e-12);
        ltlForward.OutputData["IsParallel"].Should().Be(true);
        ltlForward.OutputData["HasIntersection"].Should().Be(false);

        // 4. ThreePointAngle 大坐标弧度模式精确 90° (pi / 2)
        var angleShifted = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "ThreePointAngle"), ("AngleUnit", "Radian")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(offset + 25.0, offset),
                ["PointB"] = new Position(offset, offset),
                ["PointC"] = new Position(offset, offset + 25.0)
            });
        angleShifted.IsSuccess.Should().BeTrue(angleShifted.ErrorMessage);
        Convert.ToDouble(angleShifted.OutputData!["Angle"]).Should().BeApproximately(Math.PI * 0.5, 1e-9);
        angleShifted.OutputData["Unit"].Should().Be("Radian");
    }

    [Fact]
    public async Task DegenerateGeometry_AndLineToLineTopologyBranches_ShouldBehaveDeterministically()
    {
        var sut = CreateOperatorExecutor();

        // 重合点 / 零轴向分量 / 零长度线段 / 零长度角度边臂 / 大坐标 ULP 伪噪声点对严格失败关闭
        (await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "PointToPoint")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(15.0, 25.0),
                ["PointB"] = new Position(15.0, 25.0)
            })).ErrorMessage.Should().Contain("[DegenerateGeometry]");

        (await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "PointToPoint")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(1.0e8, 1.0e8),
                ["PointB"] = new Position(1.0e8 + 1.4901161193847656e-8, 1.0e8)
            })).ErrorMessage.Should().Contain("[DegenerateGeometry]");

        (await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "Horizontal")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(15.0, 10.0),
                ["PointB"] = new Position(15.0, 90.0)
            })).ErrorMessage.Should().Contain("[DegenerateGeometry]");

        (await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "Vertical")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(10.0, 25.0),
                ["PointB"] = new Position(90.0, 25.0)
            })).ErrorMessage.Should().Contain("[DegenerateGeometry]");

        (await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "PointToLine")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(10.0, 25.0),
                ["Line1"] = new LineData(5, 5, 5, 5)
            })).ErrorMessage.Should().Contain("[DegenerateGeometry]");

        (await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "LineToLine")),
            new Dictionary<string, object>
            {
                ["Line1"] = new LineData(0, 0, 10, 0),
                ["Line2"] = new LineData(3, 3, 3, 3)
            })).ErrorMessage.Should().Contain("[DegenerateGeometry]");

        (await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "ThreePointAngle")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(10.0, 10.0),
                ["PointB"] = new Position(10.0, 10.0),
                ["PointC"] = new Position(30.0, 10.0)
            })).ErrorMessage.Should().Contain("[DegenerateGeometry]");

        // LineToLine 横截相交、共线重叠与不相交错位线段
        var crossing = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "LineToLine"), ("DistanceModel", "Segment")),
            new Dictionary<string, object>
            {
                ["Line1"] = new LineData(0, 0, 20, 20),
                ["Line2"] = new LineData(0, 20, 20, 0)
            });
        crossing.IsSuccess.Should().BeTrue(crossing.ErrorMessage);
        Convert.ToDouble(crossing.OutputData!["Distance"]).Should().Be(0.0);
        Convert.ToDouble(crossing.OutputData["Angle"]).Should().BeApproximately(90.0, 1e-9);
        crossing.OutputData["HasIntersection"].Should().Be(true);
        crossing.OutputData["IsParallel"].Should().Be(false);
        ((Position)crossing.OutputData["Intersection"]).Should().Be(new Position(10.0, 10.0));

        var collinearOverlap = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "LineToLine"), ("DistanceModel", "Segment")),
            new Dictionary<string, object>
            {
                ["Line1"] = new LineData(0, 5, 20, 5),
                ["Line2"] = new LineData(10, 5, 30, 5)
            });
        collinearOverlap.IsSuccess.Should().BeTrue(collinearOverlap.ErrorMessage);
        Convert.ToDouble(collinearOverlap.OutputData!["Distance"]).Should().Be(0.0);
        collinearOverlap.OutputData["HasIntersection"].Should().Be(true);
        collinearOverlap.OutputData["IsParallel"].Should().Be(true);
        ((Position)collinearOverlap.OutputData["Intersection"]).X.Should().BeApproximately(15.0, 1e-9);
        ((Position)collinearOverlap.OutputData["Intersection"]).Y.Should().BeApproximately(5.0, 1e-9);

        var disjointSkew = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "LineToLine"), ("DistanceModel", "Segment")),
            new Dictionary<string, object>
            {
                ["Line1"] = new LineData(0, 0, 10, 0),
                ["Line2"] = new LineData(20, 5, 20, 15)
            });
        disjointSkew.IsSuccess.Should().BeTrue(disjointSkew.ErrorMessage);
        Convert.ToDouble(disjointSkew.OutputData!["Distance"]).Should().BeApproximately(Math.Sqrt(125.0), 1e-9);
        disjointSkew.OutputData["HasIntersection"].Should().Be(false);
        var noCross = (Position)disjointSkew.OutputData["Intersection"];
        double.IsNaN(noCross.X).Should().BeTrue();
        double.IsNaN(noCross.Y).Should().BeTrue();

        // PointToLine 线段端点钳位 vs 无限延长线正交投影
        var clampedSeg = await sut.ExecuteAsync(
            CreateOperator(("MeasureType", "PointToLine"), ("DistanceModel", "Segment")),
            new Dictionary<string, object>
            {
                ["PointA"] = new Position(26.0, 8.0),
                ["Line1"] = new LineData(0, 0, 20, 0)
            });
        clampedSeg.IsSuccess.Should().BeTrue(clampedSeg.ErrorMessage);
        Convert.ToDouble(clampedSeg.OutputData!["Distance"]).Should().BeApproximately(10.0, 1e-12);
        ((Position)clampedSeg.OutputData["FootPoint"]).Should().Be(new Position(20.0, 0.0));
    }

    [Fact]
    public void LiangBarskyAndOverlayPlan_ShouldClampAllCoordinatesWithinSafeFixedPointBounds()
    {
        var viewport = MeasureDistanceCore.CreateSafeViewport(40_000, 40_000, 64.0);
        viewport.MinX.Should().BeGreaterOrEqualTo(-MeasureDistanceCore.SafeFixedPointDrawLimit);
        viewport.MaxX.Should().BeLessOrEqualTo(MeasureDistanceCore.SafeFixedPointDrawLimit);
        viewport.MinY.Should().BeGreaterOrEqualTo(-MeasureDistanceCore.SafeFixedPointDrawLimit);
        viewport.MaxY.Should().BeLessOrEqualTo(MeasureDistanceCore.SafeFixedPointDrawLimit);

        // 穿过视口的超大坐标线段安全裁剪
        MeasureDistanceCore.TryClipSegmentLiangBarsky(-1.0e7, -1.0e7, 1.0e7, 1.0e7, viewport, out var clipped)
            .Should().BeTrue();
        Math.Abs(clipped.StartX).Should().BeLessOrEqualTo(MeasureDistanceCore.SafeFixedPointDrawLimit);
        Math.Abs(clipped.StartY).Should().BeLessOrEqualTo(MeasureDistanceCore.SafeFixedPointDrawLimit);
        Math.Abs(clipped.EndX).Should().BeLessOrEqualTo(MeasureDistanceCore.SafeFixedPointDrawLimit);
        Math.Abs(clipped.EndY).Should().BeLessOrEqualTo(MeasureDistanceCore.SafeFixedPointDrawLimit);

        // 完全位于视口外的远端线段不绘制
        var smallViewport = MeasureDistanceCore.CreateSafeViewport(640, 480, 32.0);
        MeasureDistanceCore.TryClipSegmentLiangBarsky(50_000, 50_000, 60_000, 50_000, smallViewport, out _)
            .Should().BeFalse();

        // 超大坐标几何的 OverlayPlan 所有线段、圆心、弧线顶点与文本锚点均不超过 [-16384, 16384]
        MeasureDistanceCore.TryComputeThreePointAngleGeometry(
            new MeasureDistancePoint2D(-500_000.0, 120.0),
            0.05,
            new MeasureDistancePoint2D(120.0, 120.0),
            0.05,
            new MeasureDistancePoint2D(120.0, 500_000.0),
            0.05,
            MeasureDistanceAngleUnit.Degree,
            "Degree",
            out var angleRes,
            out var err).Should().BeTrue(err);

        var plan = MeasureDistanceCore.BuildOverlayPlan(in angleRes, 640, 480);
        plan.Segments.Should().NotBeEmpty();
        plan.Segments.Should().OnlyContain(s =>
            Math.Abs(s.StartX) <= MeasureDistanceCore.SafeFixedPointDrawLimit &&
            Math.Abs(s.StartY) <= MeasureDistanceCore.SafeFixedPointDrawLimit &&
            Math.Abs(s.EndX) <= MeasureDistanceCore.SafeFixedPointDrawLimit &&
            Math.Abs(s.EndY) <= MeasureDistanceCore.SafeFixedPointDrawLimit);
        plan.Circles.Should().OnlyContain(c =>
            Math.Abs(c.CenterX) <= MeasureDistanceCore.SafeFixedPointDrawLimit &&
            Math.Abs(c.CenterY) <= MeasureDistanceCore.SafeFixedPointDrawLimit);
        plan.ArcPolyline.Should().NotBeEmpty();
        plan.ArcPolyline.Should().OnlyContain(p =>
            Math.Abs(p.X) <= MeasureDistanceCore.SafeFixedPointDrawLimit &&
            Math.Abs(p.Y) <= MeasureDistanceCore.SafeFixedPointDrawLimit);
        plan.LabelAnchor.X.Should().BeInRange(0, 639);
        plan.LabelAnchor.Y.Should().BeInRange(0, 479);
    }

    [Fact]
    public void TryComputeLineToLineGeometry_SegmentAt1e160Scale_ShouldProjectWithoutSquaredNormOverflow()
    {
        MeasureDistanceCore.TryComputeLineToLineGeometry(
            new MeasureDistanceLine2D(0.0, 0.0, 1.0e160, 0.0),
            0.0,
            new MeasureDistanceLine2D(0.5e160, 1.0e150, 0.5e160, 2.0e150),
            0.0,
            MeasureDistanceLineModel.Segment,
            "Segment",
            1.0,
            out var res,
            out var err).Should().BeTrue(err);

        res.Distance.Should().BeApproximately(1.0e150, 1e138);
        res.ClosestPoint1.X.Should().BeApproximately(0.5e160, 1e148);
        res.ClosestPoint1.Y.Should().BeApproximately(0.0, 1e138);
    }

    [Fact]
    public void TryComputeLineToLineGeometry_ToleranceTouchAndExtremeMidpoint_ShouldStayConsistentAndFinite()
    {
        // Tolerance touch in endpoint-projection fallback must report Distance == 0 together with HasIntersection == true
        MeasureDistanceCore.TryComputeLineToLineGeometry(
            new MeasureDistanceLine2D(0.0, 0.0, 10.0, 0.0),
            0.0,
            new MeasureDistanceLine2D(10.0, 5e-12, 20.0, 0.01745),
            0.0,
            MeasureDistanceLineModel.Segment,
            "Segment",
            0.01,
            out var touchRes,
            out var touchErr).Should().BeTrue(touchErr);
        touchRes.Distance.Should().Be(0.0);
        touchRes.HasIntersection.Should().BeTrue();
        touchRes.Intersection.X.Should().BeApproximately(10.0, 1e-9);
        touchRes.Intersection.Y.Should().BeApproximately(0.0, 1e-9);

        // Extreme same-sign 1e308 coordinates must not overflow local origin midpoint calculation
        MeasureDistanceCore.TryComputeLineToLineGeometry(
            new MeasureDistanceLine2D(1e308, 0.0, 1e308 + 1e295, 0.0),
            0.0,
            new MeasureDistanceLine2D(1e308, 1e295, 1e308 + 1e295, 1e295),
            0.0,
            MeasureDistanceLineModel.Segment,
            "Segment",
            0.1,
            out var extremeRes,
            out var extremeErr).Should().BeTrue(extremeErr);
        extremeRes.Distance.Should().BeApproximately(1e295, 1e283);
    }

    private static MeasureDistanceOperator CreateOperatorExecutor() =>
        new(Substitute.For<ILogger<MeasureDistanceOperator>>());

    [Fact]
    public void TryParsePointStrict_WithAnglePointSigmaPolicy_ShouldMatchAcrossPositionDictionaryJsonAndTuple()
    {
        MeasureDistanceCore.TryParsePointStrict(new Position(10, 20), "PointA", useAnglePointSigmaPolicy: true, out _, out var posSigma, out var e1)
            .Should().BeTrue(e1);
        MeasureDistanceCore.TryParsePointStrict(new Dictionary<string, object> { ["X"] = 10.0, ["Y"] = 20.0 }, "PointA", useAnglePointSigmaPolicy: true, out _, out var dictSigma, out var e2)
            .Should().BeTrue(e2);
        using var doc = System.Text.Json.JsonDocument.Parse("{\"X\":10,\"Y\":20}");
        MeasureDistanceCore.TryParsePointStrict(doc.RootElement, "PointA", useAnglePointSigmaPolicy: true, out _, out var jsonSigma, out var e3)
            .Should().BeTrue(e3);
        MeasureDistanceCore.TryParsePointStrict((10.0, 20.0), "PointA", useAnglePointSigmaPolicy: true, out _, out var tupleSigma, out var e4)
            .Should().BeTrue(e4);

        posSigma.Should().BeApproximately(0.05, 1e-12);
        dictSigma.Should().BeApproximately(0.05, 1e-12);
        jsonSigma.Should().BeApproximately(0.05, 1e-12);
        tupleSigma.Should().BeApproximately(0.05, 1e-12);
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("measure", OperatorType.Measurement, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value));
        }

        return op;
    }

    private static Dictionary<string, OperatorParameterConstraintState> ResolveStateMap(
        OperatorMetadata metadata,
        string measureType) =>
        OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["MeasureType"] = measureType })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
}
