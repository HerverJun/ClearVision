// RoiManagerCoreTests.cs
// RoiManagerCore 纯托管单元测试（零 OpenCV 原生运行时依赖，Spark Linux 本地直接全量实跑）

using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class RoiManagerCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldPreservePublicConstantsKeywords_DeclareDependencies_AndEnforceSingleCnfParameterRules()
    {
        RoiManagerOperator.SpatialContextOutputKey.Should().Be("SpatialContext");
        RoiManagerOperator.MaskSpatialContextOutputKey.Should().Be("MaskSpatialContext");
        RoiManagerOperator.ImageSpatialContextInputKey.Should().Be("ImageSpatialContext");

        var operatorClrType = typeof(RoiManagerOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
        meta.Keywords.Should().Contain("ROI管理器");

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(RoiManagerImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(RoiManagerCore),
            typeof(RoiManagerImageContractProvider),
            typeof(SpatialContextV1),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        // 每个条件参数最多只能声明 1 条 CNF [OperatorParameterRule]
        var rules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(8);
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);

        var rulesByParam = rules.ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        foreach (var rectParam in new[] { "X", "Y", "Width", "Height" })
        {
            rulesByParam[rectParam].DisabledWhenAll.Should().Equal("Shape!=Rectangle");
            rulesByParam[rectParam].HiddenWhenAll.Should().Equal("Shape!=Rectangle");
            rulesByParam[rectParam].IgnoredWhenAll.Should().Equal("Shape!=Rectangle");
            rulesByParam[rectParam].ReasonCode.Should().Be(RoiManagerCore.RectangleParamRuleReasonCode);
        }

        foreach (var circleParam in new[] { "CenterX", "CenterY", "Radius" })
        {
            rulesByParam[circleParam].DisabledWhenAll.Should().Equal("Shape!=Circle");
            rulesByParam[circleParam].HiddenWhenAll.Should().Equal("Shape!=Circle");
            rulesByParam[circleParam].IgnoredWhenAll.Should().Equal("Shape!=Circle");
            rulesByParam[circleParam].ReasonCode.Should().Be(RoiManagerCore.CircleParamRuleReasonCode);
        }

        rulesByParam["PolygonPoints"].DisabledWhenAll.Should().Equal("Shape!=Polygon");
        rulesByParam["PolygonPoints"].HiddenWhenAll.Should().Equal("Shape!=Polygon");
        rulesByParam["PolygonPoints"].IgnoredWhenAll.Should().Equal("Shape!=Polygon");
        rulesByParam["PolygonPoints"].ReasonCode.Should().Be(RoiManagerCore.PolygonParamRuleReasonCode);

        // 反射核验 RoiManagerCore 与 RoiManagerImageContractProvider 所有成员签名零 OpenCvSharp 类型依赖
        foreach (var pureType in new[] { typeof(RoiManagerCore), typeof(RoiManagerImageContractProvider) })
        {
            foreach (var method in pureType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                method.ReturnType.Namespace.Should().NotBe("OpenCvSharp", $"{pureType.Name}.{method.Name}");
                foreach (var p in method.GetParameters())
                {
                    p.ParameterType.Namespace.Should().NotBe("OpenCvSharp", $"{pureType.Name}.{method.Name}.{p.Name}");
                }
            }
        }

        var metadata = new OperatorFactory().GetMetadata(OperatorType.RoiManager);
        metadata.Should().NotBeNull();
        metadata!.InputPorts.Select(p => p.Name).Should().Equal("Image");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("Image", "Mask", "SpatialContext");

        var rectStates = EvaluateStates(metadata, "Rectangle");
        foreach (var active in new[] { "X", "Y", "Width", "Height" })
        {
            rectStates[active].EffectiveDisabled.Should().BeFalse();
            rectStates[active].EffectiveVisible.Should().BeTrue();
            rectStates[active].EffectiveIgnored.Should().BeFalse();
        }

        foreach (var inactive in new[] { "CenterX", "CenterY", "Radius", "PolygonPoints" })
        {
            rectStates[inactive].EffectiveDisabled.Should().BeTrue();
            rectStates[inactive].EffectiveVisible.Should().BeFalse();
            rectStates[inactive].EffectiveIgnored.Should().BeTrue();
        }

        var circleStates = EvaluateStates(metadata, "Circle");
        foreach (var active in new[] { "CenterX", "CenterY", "Radius" })
        {
            circleStates[active].EffectiveDisabled.Should().BeFalse();
            circleStates[active].EffectiveVisible.Should().BeTrue();
            circleStates[active].EffectiveIgnored.Should().BeFalse();
        }

        foreach (var inactive in new[] { "X", "Y", "Width", "Height", "PolygonPoints" })
        {
            circleStates[inactive].EffectiveDisabled.Should().BeTrue();
            circleStates[inactive].EffectiveVisible.Should().BeFalse();
            circleStates[inactive].EffectiveIgnored.Should().BeTrue();
        }

        var polygonStates = EvaluateStates(metadata, "Polygon");
        polygonStates["PolygonPoints"].EffectiveDisabled.Should().BeFalse();
        polygonStates["PolygonPoints"].EffectiveVisible.Should().BeTrue();
        polygonStates["PolygonPoints"].EffectiveIgnored.Should().BeFalse();
        foreach (var inactive in new[] { "X", "Y", "Width", "Height", "CenterX", "CenterY", "Radius" })
        {
            polygonStates[inactive].EffectiveDisabled.Should().BeTrue();
            polygonStates[inactive].EffectiveVisible.Should().BeFalse();
            polygonStates[inactive].EffectiveIgnored.Should().BeTrue();
        }
    }

    [Fact]
    public void ImageContractProvider_ShouldCoverAll28ExactDefaultVariants_ZeroUnknown_AndZeroImplicitRangeScaling()
    {
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(RoiManagerOperator),
            OperatorType.RoiManager);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NativeDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");

        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().OnlyContain(v => v.Mode == "Default");
        contract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Should().OnlyContain(v =>
            v.Verification == ImageContractVerification.VerifiedSupport &&
            !v.ConversionPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase));
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == RoiManagerCore.FailureCodeNonFiniteInput);

        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        rejected.Should().HaveCount(19);
        rejected.Where(v => v.Channels == 2)
            .Should().HaveCount(7)
            .And.OnlyContain(v =>
                v.Verification == ImageContractVerification.VerifiedRejection &&
                v.FailureCode == RoiManagerCore.FailureCodeChannelsUnsupported);
        rejected.Where(v => v.Channels != 2)
            .Should().HaveCount(12)
            .And.OnlyContain(v =>
                v.Verification == ImageContractVerification.VerifiedRejection &&
                v.FailureCode == RoiManagerCore.FailureCodeDepthUnsupported);
    }

    [Fact]
    public void TryValidateImageLayout_ShouldEnforceDepthChannelsAndFloatFiniteness()
    {
        foreach (var depth in new[] { "CV_8U", "CV_16U", "CV_32F" })
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                RoiManagerCore.TryValidateImageLayout(depth, ch, hasNonFiniteFloat: false, out var code, out var err)
                    .Should().BeTrue($"{depth}C{ch}: {err}");
                code.Should().BeEmpty();
            }

            RoiManagerCore.TryValidateImageLayout(depth, 2, hasNonFiniteFloat: false, out var c2Code, out _)
                .Should().BeFalse();
            c2Code.Should().Be(RoiManagerCore.FailureCodeChannelsUnsupported);
        }

        foreach (var rejectedDepth in new[] { "CV_8S", "CV_16S", "CV_32S", "CV_64F" })
        {
            RoiManagerCore.TryValidateImageLayout(rejectedDepth, 1, hasNonFiniteFloat: false, out var depthCode, out _)
                .Should().BeFalse();
            depthCode.Should().Be(RoiManagerCore.FailureCodeDepthUnsupported);

            RoiManagerCore.TryValidateImageLayout(rejectedDepth, 2, hasNonFiniteFloat: false, out var c2Code, out _)
                .Should().BeFalse();
            c2Code.Should().Be(RoiManagerCore.FailureCodeChannelsUnsupported);
        }

        RoiManagerCore.TryValidateImageLayout("CV_32F", 3, hasNonFiniteFloat: true, out var nanCode, out var nanErr)
            .Should().BeFalse();
        nanCode.Should().Be(RoiManagerCore.FailureCodeNonFiniteInput);
        nanErr.Should().Contain(RoiManagerCore.FailureCodeNonFiniteInput);
    }

    [Theory]
    [InlineData("Rectangle|矩形", "Crop|裁剪", "Rectangle", "Crop")]
    [InlineData(" circle | 圆形 ", " mask | 掩膜 ", "Circle", "Mask")]
    [InlineData("POLYGON", "crop", "Polygon", "Crop")]
    public void TryResolveParameters_ShouldNormalizeShapeAndOperationTokens(
        string rawShape,
        string rawOperation,
        string expectedShapeName,
        string expectedOpName)
    {
        var op = CreateRawOperator(
            ("Shape", rawShape),
            ("Operation", rawOperation));

        RoiManagerCore.TryResolveParameters(op, out var parameters, out var error)
            .Should().BeTrue(error);
        parameters.Shape.ToString().Should().Be(expectedShapeName);
        parameters.CanonicalShape.Should().Be(expectedShapeName);
        parameters.Operation.ToString().Should().Be(expectedOpName);
        parameters.CanonicalOperation.Should().Be(expectedOpName);
    }

    [Theory]
    [InlineData("", "Crop")]
    [InlineData("   ", "Crop")]
    [InlineData("Triangle", "Crop")]
    [InlineData("|矩形", "Crop")]
    [InlineData("Rectangle", "")]
    [InlineData("Rectangle", "Subtract")]
    public void ValidateParameters_ShouldRejectInvalidShapeOrOperation(string rawShape, string rawOperation)
    {
        var op = CreateRawOperator(
            ("Shape", rawShape),
            ("Operation", rawOperation));

        var validation = RoiManagerCore.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ShouldPhysicallyIsolateInactiveShapeParameters()
    {
        // Rectangle 激活时：Circle 和 Polygon 的非法/越界/损坏参数绝不读取、绝不报错
        var rectOp = CreateRawOperator(
            ("Shape", "Rectangle"),
            ("Operation", "Crop"),
            ("X", 10),
            ("Y", 20),
            ("Width", 60),
            ("Height", 40),
            ("CenterX", "NaN"),
            ("CenterY", true),
            ("Radius", -999),
            ("PolygonPoints", "{corrupted-json"));
        RoiManagerCore.ValidateParameters(rectOp).IsValid.Should().BeTrue();
        RoiManagerCore.TryResolveParameters(rectOp, out var rectParams, out var rectErr).Should().BeTrue(rectErr);
        rectParams.X.Should().Be(10);
        rectParams.Width.Should().Be(60);

        // Circle 激活时：Rectangle 和 Polygon 的非法参数完全物理隔离
        var circleOp = CreateRawOperator(
            ("Shape", "Circle"),
            ("Operation", "Mask"),
            ("X", -500),
            ("Y", "1,000"),
            ("Width", 0),
            ("Height", 12.5),
            ("CenterX", -30),
            ("CenterY", 45),
            ("Radius", 50),
            ("PolygonPoints", "[[1,1]]"));
        RoiManagerCore.ValidateParameters(circleOp).IsValid.Should().BeTrue();
        RoiManagerCore.TryResolveParameters(circleOp, out var circleParams, out var circleErr).Should().BeTrue(circleErr);
        circleParams.CenterX.Should().Be(-30);
        circleParams.Radius.Should().Be(50);

        // Polygon 激活时：Rectangle 和 Circle 的非法参数完全物理隔离
        var polyOp = CreateRawOperator(
            ("Shape", "Polygon"),
            ("Operation", "Crop"),
            ("X", true),
            ("Width", -1),
            ("Height", "bad"),
            ("CenterX", "Infinity"),
            ("Radius", 0),
            ("PolygonPoints", "[[0,0],[20,0],[10,15]]"));
        RoiManagerCore.ValidateParameters(polyOp).IsValid.Should().BeTrue();
        RoiManagerCore.TryResolveParameters(polyOp, out var polyParams, out var polyErr).Should().BeTrue(polyErr);
        polyParams.PolygonVertices.Should().HaveCount(3);

        // 直接核验原始非有限浮点与小数浮点被严格整型解析器拒绝
        RoiManagerCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
        RoiManagerCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();
        RoiManagerCore.TryParseStrictInt(double.NegativeInfinity, out _).Should().BeFalse();
        RoiManagerCore.TryParseStrictInt(12.5, out _).Should().BeFalse();
        RoiManagerCore.TryParseStrictInt(12.0, out var exactTwelve).Should().BeTrue();
        exactTwelve.Should().Be(12);
    }

    [Theory]
    [InlineData("X", -1)]
    [InlineData("Y", -5)]
    [InlineData("Width", 0)]
    [InlineData("Height", -10)]
    [InlineData("X", "1,000")]
    [InlineData("Y", "12.5")]
    [InlineData("Width", 12.5)]
    [InlineData("Height", true)]
    [InlineData("Width", 3_000_000_000L)]
    public void ValidateParameters_Rectangle_ShouldRejectOutOfRangeFractionalThousandsOrBoolIntegers(
        string paramName,
        object badValue)
    {
        var op = CreateRawOperator(
            ("Shape", "Rectangle"),
            (paramName, badValue));

        RoiManagerCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("CenterX", "1,200")]
    [InlineData("CenterY", 8.25)]
    [InlineData("CenterX", false)]
    [InlineData("Radius", 0)]
    [InlineData("Radius", -3)]
    [InlineData("Radius", "50.5")]
    public void ValidateParameters_Circle_ShouldRejectInvalidIntegerParameters(
        string paramName,
        object badValue)
    {
        var op = CreateRawOperator(
            ("Shape", "Circle"),
            (paramName, badValue));

        RoiManagerCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[]")]
    [InlineData(" [ \n ] ")]
    public void TryResolveParameters_Polygon_WithEmptyOrUnconfiguredArray_ShouldEnableFullImageFallback(
        string? rawPolygonJson)
    {
        var op = rawPolygonJson is null
            ? CreateRawOperator(("Shape", "Polygon"))
            : CreateRawOperator(("Shape", "Polygon"), ("PolygonPoints", rawPolygonJson));

        RoiManagerCore.ValidateParameters(op).IsValid.Should().BeTrue();
        RoiManagerCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        parameters.PolygonUseFullImageFallback.Should().BeTrue();

        RoiManagerCore.TryBuildExecutionPlan(parameters, 10, 8, out var plan, out var planErr)
            .Should().BeTrue(planErr);
        plan.OutputBounds.Should().Be(new RoiManagerRect(0, 0, 10, 8));
        plan.RegionBounds.Should().Be(new RoiManagerRect(0, 0, 10, 8));
    }

    [Theory]
    [InlineData("{bad")]
    [InlineData("[1,2")]
    [InlineData("{}")]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("[[10,10]]")]
    [InlineData("[[10,10],[50,50]]")]
    [InlineData("[[10],[20,20],[30,40]]")]
    [InlineData("[[10,10,1],[20,20],[10,40]]")]
    [InlineData("[[10,10],null,[10,40]]")]
    [InlineData("[[true,10],[20,20],[10,40]]")]
    [InlineData("[[\"1,000\",10],[20,20],[10,40]]")]
    [InlineData("[[\"NaN\",10],[20,20],[10,40]]")]
    [InlineData("[[\"Infinity\",10],[20,20],[10,40]]")]
    [InlineData("[[1e155,0],[2e155,0],[0,1e155]]")]
    [InlineData("[[0,0],[5,5],[10,10]]")]
    [InlineData("[[0.1,0.2],[1.3,2.6],[2.5,5.0]]")]
    [InlineData("[[10,10],[10,10],[10,10],[10,10]]")]
    [InlineData("[{\"x\":10,\"X\":10,\"y\":20},{\"x\":30,\"y\":20},{\"x\":20,\"y\":40}]")]
    [InlineData("[{\"x\":10,\"pixelX\":10,\"y\":20},{\"x\":30,\"y\":20},{\"x\":20,\"y\":40}]")]
    [InlineData("[{\"PIXELX\":10,\"y\":20},{\"x\":30,\"y\":20},{\"x\":20,\"y\":40}]")]
    [InlineData("[{\"x\":10},{\"x\":30,\"y\":20},{\"x\":20,\"y\":40}]")]
    public void ValidateParameters_Polygon_ShouldFailClosedOnMalformedDegenerateOrConflictingInputs(
        string invalidPolygonJson)
    {
        var op = CreateRawOperator(
            ("Shape", "Polygon"),
            ("PolygonPoints", invalidPolygonJson));

        var validation = RoiManagerCore.ValidateParameters(op);
        validation.IsValid.Should().BeFalse($"expected '{invalidPolygonJson}' to fail closed");
    }

    [Fact]
    public void TryParsePolygonPointsJson_ShouldAcceptAllSupportedObjectAliasesAndInvariantNumericStrings()
    {
        const string json =
            """
            [
              {"x": "2.5", "y": "3.5"},
              {"ImageX": 22.5, "ImageY": 3.5},
              {"pixelX": 22.5, "pixelY": 18.5},
              {"X": 2.5, "Y": 18.5}
            ]
            """;

        RoiManagerCore.TryParsePolygonPointsJson(json, out var fallback, out var vertices, out var error)
            .Should().BeTrue(error);
        fallback.Should().BeFalse();
        vertices.Should().HaveCount(4);
        RoiManagerCore.TryComputePolygonArea(vertices, out var area, out _).Should().BeTrue();
        area.Should().BeApproximately(300.0, 1e-9);
    }

    [Fact]
    public void TryComputePolygonArea_WithLargeCoordinateOffset_ShouldAvoidCatastrophicCancellationAndDetectCollinearity()
    {
        // 大偏移 (1e12, 1e12) 下的 100×100 直角三角形，真实面积 = 5000
        const double baseOffset = 1e12;
        var shiftedTriangle = new[]
        {
            new RoiManagerPoint2D(baseOffset, baseOffset),
            new RoiManagerPoint2D(baseOffset + 100.0, baseOffset),
            new RoiManagerPoint2D(baseOffset + 100.0, baseOffset + 100.0)
        };
        RoiManagerCore.TryComputePolygonArea(shiftedTriangle, out var area, out var tol).Should().BeTrue();
        area.Should().BeApproximately(5000.0, 1e-6);
        area.Should().BeGreaterThan(tol);

        // 大偏移共线点必须精确检出零面积退化
        var shiftedCollinear = new[]
        {
            new RoiManagerPoint2D(baseOffset, baseOffset),
            new RoiManagerPoint2D(baseOffset + 25.0, baseOffset + 50.0),
            new RoiManagerPoint2D(baseOffset + 75.0, baseOffset + 150.0)
        };
        var collinearJson = string.Create(
            CultureInfo.InvariantCulture,
            $"[[{shiftedCollinear[0].X:R},{shiftedCollinear[0].Y:R}],[{shiftedCollinear[1].X:R},{shiftedCollinear[1].Y:R}],[{shiftedCollinear[2].X:R},{shiftedCollinear[2].Y:R}]]");
        RoiManagerCore.TryParsePolygonPointsJson(collinearJson, out _, out _, out _)
            .Should().BeFalse();
    }

    [Fact]
    public void TryBuildExecutionPlan_Polygon_ShouldUseSutherlandHodgmanClippingAndRejectZeroIntersection()
    {
        // 1. 斜三角形穿过 200×100 画布：验证 Sutherland-Hodgman 精确梯形裁剪（而非旧版逐顶点钳位变形）
        var crossingOp = CreateRawOperator(
            ("Shape", "Polygon"),
            ("Operation", "Crop"),
            ("PolygonPoints", "[[-50000,50],[50000,-10],[50000,110]]"));
        RoiManagerCore.TryResolveParameters(crossingOp, out var crossingParams, out var err).Should().BeTrue(err);
        RoiManagerCore.TryBuildExecutionPlan(crossingParams, 200, 100, out var crossingPlan, out err).Should().BeTrue(err);

        // 在 x=0 处 y∈[20,80]，在 x=200 处 y∈[19.88,80.12] -> 外接整数盒 Y=19, Bottom=81, Height=62（旧版逐顶点钳位会错误变成 Y=0, Height=100）
        crossingPlan.OutputBounds.Should().Be(new RoiManagerRect(0, 19, 200, 62));
        crossingPlan.ClippedPolygon.Should().OnlyContain(pt =>
            pt.X >= 0.0 && pt.X <= 200.0 && pt.Y >= 0.0 && pt.Y <= 100.0);

        // 2. 完全在图像外侧或仅擦过边界/角点的零交集多边形必须严格失败关闭，绝不回退全图
        foreach (var disjointJson in new[]
                 {
                     "[[150,10],[250,10],[200,80]]",
                     "[[100,10],[150,50],[100,90]]",
                     "[[100,100],[150,100],[100,150]]"
                 })
        {
            var disjointOp = CreateRawOperator(
                ("Shape", "Polygon"),
                ("Operation", "Crop"),
                ("PolygonPoints", disjointJson));
            RoiManagerCore.TryResolveParameters(disjointOp, out var disjointParams, out var pErr).Should().BeTrue(pErr);
            RoiManagerCore.TryBuildExecutionPlan(disjointParams, 100, 100, out _, out var planError)
                .Should().BeFalse();
            planError.Should().Be(RoiManagerCore.OutOfBoundsErrorMessage);
        }
    }

    [Fact]
    public void TryCreateCircleBounds_AndLargeRadiusRasterization_ShouldMatchLockedOffsetsRejectCornerMissAndAvoidOverflow()
    {
        // 锁定既有单测边界公式
        RoiManagerCore.TryCreateCircleBounds(10, 10, 8, 8, 3, out var b1).Should().BeTrue();
        b1.Should().Be(new RoiManagerRect(5, 5, 5, 5));

        RoiManagerCore.TryCreateCircleBounds(10, 10, -2, 5, 5, out var b2).Should().BeTrue();
        b2.Should().Be(new RoiManagerRect(0, 0, 3, 10));

        // 外接正方形与画布重叠但圆本体未触及画布角点，必须拒绝
        RoiManagerCore.TryCreateCircleBounds(10, 10, -4, -4, 5, out _).Should().BeFalse();
        RoiManagerCore.TryCreateCircleBounds(10, 10, 12, 12, 4, out _).Should().BeFalse();

        // 超大半径圆弧穿过 200×100 图像（CenterX=-50000, CenterY=50, Radius=50050）
        RoiManagerCore.RequiresManagedCircleRasterization(-50000, 50, 50050, 200, 100).Should().BeTrue();
        RoiManagerCore.TryCreateCircleBounds(200, 100, -50000, 50, 50050, out var largeBounds).Should().BeTrue();
        largeBounds.Should().Be(new RoiManagerRect(0, 0, 50, 100));

        var mask = new byte[200 * 100];
        RoiManagerCore.RasterizeCircleMask(mask, 200, 100, 200, -50000, 50, 50050);

        // y=50 水平中心线处弦覆盖 x ∈ [0, 50]，x=51 为 0
        mask[(50 * 200) + 0].Should().Be(255);
        mask[(50 * 200) + 50].Should().Be(255);
        mask[(50 * 200) + 51].Should().Be(0);

        // y=0 处 Δy=50，halfChord = sqrt(50000 * 50100) ≈ 50049.975 -> x ∈ [0, 49] 为 255，x=50 为 0
        mask[(0 * 200) + 49].Should().Be(255);
        mask[(0 * 200) + 50].Should().Be(0);

        // Codex P2 #4986290032 回归：圆心 (10,10) 半径 5 在常规画布与 16001 宽画布下均须包含四向极点 (10,5), (10,15), (5,10), (15,10)
        var smallCircleMask = new byte[32 * 32];
        RoiManagerCore.RasterizeCircleMask(smallCircleMask, 32, 32, 32, 10, 10, 5);
        smallCircleMask[(5 * 32) + 10].Should().Be(255);
        smallCircleMask[(15 * 32) + 10].Should().Be(255);
        smallCircleMask[(10 * 32) + 5].Should().Be(255);
        smallCircleMask[(10 * 32) + 15].Should().Be(255);
        smallCircleMask[(16 * 32) + 10].Should().Be(0);
        smallCircleMask[(10 * 32) + 16].Should().Be(0);
    }

    [Fact]
    public void RasterizePolygonMask_ShouldAccuratelyFillClippedPolygonInterior()
    {
        var poly = new[]
        {
            new RoiManagerPoint2D(2.0, 3.0),
            new RoiManagerPoint2D(7.0, 3.0),
            new RoiManagerPoint2D(7.0, 8.0),
            new RoiManagerPoint2D(2.0, 8.0)
        };
        var mask = new byte[12 * 10];
        RoiManagerCore.RasterizePolygonMask(mask, 12, 10, 12, poly);

        // 与 OpenCV Cv2.FillPoly(LINE_8, shift=0) 整数边界包含语义一致：[2..7] × [3..8] 共 6×6 = 36 像素
        mask.Count(b => b == 255).Should().Be(36);
        mask[(3 * 12) + 2].Should().Be(255);
        mask[(7 * 12) + 6].Should().Be(255);
        mask[(3 * 12) + 7].Should().Be(255);
        mask[(8 * 12) + 7].Should().Be(255);
        mask[(3 * 12) + 8].Should().Be(0);
        mask[(9 * 12) + 2].Should().Be(0);

        // Codex P2 #4986078648 回归：[[10,10],[20,10],[20,20],[10,20]] 在常规画布与超 16384 宽画布下均须包含第 20 行与第 20 列（11×11 = 121 像素）
        var square10To20 = new[]
        {
            new RoiManagerIntPoint(10, 10),
            new RoiManagerIntPoint(20, 10),
            new RoiManagerIntPoint(20, 20),
            new RoiManagerIntPoint(10, 20)
        };
        var smallMask = new byte[32 * 32];
        RoiManagerCore.RasterizePolygonMask(smallMask, 32, 32, 32, square10To20);
        smallMask.Count(b => b == 255).Should().Be(121);
        smallMask[(20 * 32) + 20].Should().Be(255);
        smallMask[(20 * 32) + 10].Should().Be(255);
        smallMask[(10 * 32) + 20].Should().Be(255);
        smallMask[(21 * 32) + 20].Should().Be(0);
        smallMask[(20 * 32) + 21].Should().Be(0);

        const int wideW = 16400;
        const int wideH = 32;
        var wideMask = new byte[wideW * wideH];
        RoiManagerCore.RasterizePolygonMask(wideMask, wideW, wideH, wideW, square10To20);
        wideMask.Count(b => b == 255).Should().Be(121);
        for (var y = 0; y < wideH; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                wideMask[(y * wideW) + x].Should().Be(smallMask[(y * 32) + x]);
            }
        }
    }

    [Fact]
    public void SpatialContextHelpers_ShouldComposeCropOffsetsPassThroughMaskAndFallbackOnMalformedUpstreamJson()
    {
        var imagePortId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var maskPortId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var op = new Operator("ROI", OperatorType.RoiManager, 0, 0);
        op.LoadOutputPort(imagePortId, "Image", PortDataType.Image);
        op.LoadOutputPort(maskPortId, "Mask", PortDataType.Image);

        // 畸形上游 SpatialContext JSON 容错回退至 DefaultImageFull()
        var malformedInputs = new Dictionary<string, object>
        {
            [RoiManagerOperator.ImageSpatialContextInputKey] = "{broken-json",
            [RoiManagerOperator.SpatialContextOutputKey] = "[not-an-object"
        };
        var fallbackContext = RoiManagerCore.ResolveInputSpatialContext(malformedInputs);
        fallbackContext.CurrentFrame.Should().Be(FrameRefV1.ImageFull());

        // ImageSpatialContext 优先级高于 SpatialContext，且支持多级 Crop 平移复合
        var upstreamLocal = new FrameRefV1("roi.local.parent.image", SpatialFrameKindV1.RoiLocal, SpatialUnitV1.Pixel, "image.full");
        var upstreamContext = new SpatialContextV1(
            upstreamLocal,
            [
                SpatialTransform2DV1.Identity(FrameRefV1.ImageFull()),
                new SpatialTransform2DV1(upstreamLocal, FrameRefV1.ImageFull(), [[1, 0, 12], [0, 1, 7], [0, 0, 1]])
            ]);
        var upstreamJson = JsonSerializer.Serialize(upstreamContext, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var scopedInputs = new Dictionary<string, object>
        {
            [RoiManagerOperator.ImageSpatialContextInputKey] = upstreamJson,
            [RoiManagerOperator.SpatialContextOutputKey] = SpatialContextV1.DefaultImageFull()
        };
        var resolvedUpstream = RoiManagerCore.ResolveInputSpatialContext(scopedInputs);
        resolvedUpstream.CurrentFrame.FrameId.Should().Be("roi.local.parent.image");

        var cropContext = RoiManagerCore.BuildImageSpatialContext(
            resolvedUpstream,
            op,
            RoiManagerOperation.Crop,
            new RoiManagerRect(4, 9, 20, 15));
        cropContext.Binding.SourceOperatorId.Should().Be(op.Id);
        cropContext.Binding.OutputPortId.Should().Be(imagePortId);
        cropContext.Binding.OutputName.Should().Be("Image");
        cropContext.TryResolveTransform(cropContext.CurrentFrame, FrameRefV1.ImageFull(), out var localToFull, out var err)
            .Should().BeTrue(err);
        localToFull.TryApply(3, 5, out var fx, out var fy, out err).Should().BeTrue(err);
        fx.Should().BeApproximately(12 + 4 + 3, 1e-12);
        fy.Should().BeApproximately(7 + 9 + 5, 1e-12);

        var maskContext = RoiManagerCore.BuildPassThroughSpatialContext(resolvedUpstream, op, "Mask");
        maskContext.CurrentFrame.Should().Be(upstreamLocal);
        maskContext.Binding.OutputPortId.Should().Be(maskPortId);
        maskContext.Binding.OutputName.Should().Be("Mask");
    }

    [Fact]
    public void TryGetInputEntryCaseInsensitive_ShouldFindLowercaseImageAndRejectConflictingDuplicateKeys()
    {
        var lowerDict = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["image"] = "payload"
        };
        RoiManagerCore.TryGetInputEntryCaseInsensitive(lowerDict, "Image", out var key, out var hasVal, out var val, out var err)
            .Should().BeTrue(err);
        key.Should().Be("image");
        hasVal.Should().BeTrue();
        val.Should().Be("payload");

        var conflictDict = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Image"] = "payload1",
            ["image"] = "payload2"
        };
        RoiManagerCore.TryGetInputEntryCaseInsensitive(conflictDict, "Image", out _, out _, out _, out var conflictErr)
            .Should().BeFalse();
        conflictErr.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("Rectangle|")]
    [InlineData("|矩形")]
    [InlineData("Rectangle|矩形|extra")]
    public void ValidateParameters_MalformedPipeEnumOptions_ShouldFailClosed(string malformedShape)
    {
        var op = CreateRawOperator(("Shape", malformedShape));
        var validation = RoiManagerCore.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_DuplicateCaseInsensitiveParameters_ShouldFailClosed()
    {
        var op = CreateRawOperator(("Shape", "Rectangle"), ("shape", "Circle"));
        var validation = RoiManagerCore.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryBuildExecutionPlan_LargeRadiusCircleMissingNearestPixelAndRightEdgePolygon_ShouldRejectOutOfBounds()
    {
        // Large radius circle (R=1e8, center=(100000009, 10)) on 10x10 canvas:
        // double SafeHypot(-1e8, -1) rounds to 1e8, while exact Int128 dx^2 + dy^2 = 1e16 + 1 > R^2 covers zero pixels
        RoiManagerCore.TryCreateCircleBounds(10, 10, 100_000_009, 10, 100_000_000, out _)
            .Should().BeFalse();

        // Polygon intersecting only [99.6, 100] edge strip rounds all vertices to x == 100 (outside [0..99])
        var edgeOp = CreateRawOperator(
            ("Shape", "Polygon"),
            ("Operation", "Mask"),
            ("PolygonPoints", "[[99.6, 10], [105, 10], [105, 20], [99.6, 20]]"));
        RoiManagerCore.TryResolveParameters(edgeOp, out var edgeParams, out var parseErr).Should().BeTrue(parseErr);
        RoiManagerCore.TryBuildExecutionPlan(edgeParams, 100, 100, out _, out var planErr)
            .Should().BeFalse();
        planErr.Should().Contain("ROI区域超出图像边界");
    }

    [Fact]
    public void RasterizePolygonMask_RightToLeftNon45DegreeEdge_ShouldMatchLeftToRightAndIncludeBoundaryTiePixel()
    {
        // Reproducer [[12,11],[10,10],[10,14]]: right-to-left top diagonal (12,11)->(10,10) must include (11,10)
        // and produce bit-identical mask regardless of vertex winding order.
        var clockwise = new[]
        {
            new RoiManagerIntPoint(12, 11),
            new RoiManagerIntPoint(10, 10),
            new RoiManagerIntPoint(10, 14)
        };
        var reversed = new[]
        {
            new RoiManagerIntPoint(10, 14),
            new RoiManagerIntPoint(10, 10),
            new RoiManagerIntPoint(12, 11)
        };

        var maskCw = new byte[32 * 32];
        var maskRev = new byte[32 * 32];
        RoiManagerCore.RasterizePolygonMask(maskCw, 32, 32, 32, clockwise);
        RoiManagerCore.RasterizePolygonMask(maskRev, 32, 32, 32, reversed);

        maskCw[(10 * 32) + 11].Should().Be(255);
        maskCw.Should().Equal(maskRev);
    }

    [Fact]
    public void TryBuildExecutionPlan_SubpixelPolygonWithZeroRasterizedPixelsInCropBounds_ShouldFailClosed()
    {
        // 亚像素三角形完全落在 [1.6, 1.9]×[1.6, 1.9]：外包裁剪框 (1,1,1,1) 仅含像素 (1,1)，但顶点舍入到 (2,2) 落在裁剪框外，必须 fail-closed
        var op = CreateRawOperator(
            ("Shape", "Polygon"),
            ("Operation", "Crop"),
            ("PolygonPoints", "[[1.6,1.6],[1.9,1.6],[1.9,1.9]]"));

        RoiManagerCore.TryResolveParameters(op, out var parameters, out var err).Should().BeTrue(err);
        RoiManagerCore.TryBuildExecutionPlan(parameters, 10, 10, out _, out var planErr).Should().BeFalse();
        planErr.Should().Contain("ROI区域超出图像边界");
    }

    private static Dictionary<string, OperatorParameterConstraintState> EvaluateStates(
        OperatorMetadata metadata,
        string shape) =>
        OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["Shape"] = shape })
            .GroupBy(item => item.Constraint.Parameter, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

    private static Operator CreateRawOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("ROI", OperatorType.RoiManager, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value));
        }

        return op;
    }
}
