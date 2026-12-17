using System.Collections;
using System.Collections.ObjectModel;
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

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PointCorrectionCoreTests
{
    [Fact]
    public void Metadata_ShouldPreserveCalibrationKeywords_DeclareDependency_AndEnforceSingleCnfParameterRules()
    {
        var operatorType = typeof(PointCorrectionOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
        meta.Description.Should().Contain("像素空间");
        meta.Description.Should().Contain("标定");

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(PointCorrectionCore));

        var ruleAttributes = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        ruleAttributes.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(group => group.Count() == 1, "each parameter must declare at most one CNF rule");

        var metadata = new OperatorFactory().GetMetadata(OperatorType.PointCorrection)!;
        metadata.InputPorts.Select(p => p.Name).Should().Equal(
            "DetectedPoint",
            "DetectedAngle",
            "ReferencePoint",
            "ReferenceAngle",
            "RotationCenter",
            "TargetPoints");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal(
            "CorrectionX",
            "CorrectionY",
            "CorrectionAngle",
            "TransformMatrix",
            "TransformUnit",
            "CorrectedPoints");
        metadata.Parameters.Select(p => p.Name).Should().Equal(
            "CorrectionMode",
            "OutputUnit",
            "PixelSize",
            "MaxAllowedDistance",
            "RotationCenterMode",
            "RotationCenterX",
            "RotationCenterY");
        metadata.Parameters.Single(p => p.Name == "RotationCenterMode").DefaultValue.Should().Be("Origin");

        // 默认态：TranslationOnly + Pixel
        var defaultStates = ResolveStateMap(metadata, new Dictionary<string, object?>());
        defaultStates["PixelSize"].EffectiveDisabled.Should().BeTrue();
        defaultStates["PixelSize"].EffectiveVisible.Should().BeFalse();
        defaultStates["PixelSize"].EffectiveIgnored.Should().BeTrue();
        defaultStates["RotationCenterMode"].EffectiveDisabled.Should().BeTrue();
        defaultStates["RotationCenterMode"].EffectiveVisible.Should().BeFalse();
        defaultStates["RotationCenterMode"].EffectiveIgnored.Should().BeTrue();
        defaultStates["RotationCenterX"].EffectiveDisabled.Should().BeTrue();
        defaultStates["RotationCenterX"].EffectiveVisible.Should().BeFalse();
        defaultStates["RotationCenterX"].EffectiveIgnored.Should().BeTrue();
        defaultStates["RotationCenterY"].EffectiveDisabled.Should().BeTrue();
        defaultStates["RotationCenterY"].EffectiveVisible.Should().BeFalse();
        defaultStates["RotationCenterY"].EffectiveIgnored.Should().BeTrue();

        // TranslationOnly + 残留 RotationCenterMode=Custom 时，DisabledWhenAny 的 OR 语义仍必须禁用/隐藏/忽略 RotationCenterX/Y
        var staleCustomInTranslationOnly = ResolveStateMap(
            metadata,
            new Dictionary<string, object?>
            {
                ["CorrectionMode"] = "TranslationOnly",
                ["OutputUnit"] = "mm",
                ["RotationCenterMode"] = "Custom"
            });
        staleCustomInTranslationOnly["PixelSize"].EffectiveDisabled.Should().BeFalse();
        staleCustomInTranslationOnly["PixelSize"].EffectiveVisible.Should().BeTrue();
        staleCustomInTranslationOnly["PixelSize"].EffectiveIgnored.Should().BeFalse();
        staleCustomInTranslationOnly["RotationCenterMode"].EffectiveDisabled.Should().BeTrue();
        staleCustomInTranslationOnly["RotationCenterX"].EffectiveDisabled.Should().BeTrue();
        staleCustomInTranslationOnly["RotationCenterX"].EffectiveVisible.Should().BeFalse();
        staleCustomInTranslationOnly["RotationCenterX"].EffectiveIgnored.Should().BeTrue();
        staleCustomInTranslationOnly["RotationCenterY"].EffectiveDisabled.Should().BeTrue();

        // TranslationRotation + DetectedPoint：RotationCenterMode 启用，RotationCenterX/Y 仍禁用/隐藏/忽略
        var rotationDetectedPivot = ResolveStateMap(
            metadata,
            new Dictionary<string, object?>
            {
                ["CorrectionMode"] = "TranslationRotation",
                ["RotationCenterMode"] = "DetectedPoint"
            });
        rotationDetectedPivot["RotationCenterMode"].EffectiveDisabled.Should().BeFalse();
        rotationDetectedPivot["RotationCenterMode"].EffectiveVisible.Should().BeTrue();
        rotationDetectedPivot["RotationCenterMode"].EffectiveIgnored.Should().BeFalse();
        rotationDetectedPivot["RotationCenterX"].EffectiveDisabled.Should().BeTrue();
        rotationDetectedPivot["RotationCenterX"].EffectiveVisible.Should().BeFalse();
        rotationDetectedPivot["RotationCenterX"].EffectiveIgnored.Should().BeTrue();

        // TranslationRotation + Custom：RotationCenterX/Y 全部激活且绑定 SatisfiedByInputPorts = ["RotationCenter"]
        var rotationCustomPivot = ResolveStateMap(
            metadata,
            new Dictionary<string, object?>
            {
                ["CorrectionMode"] = "TranslationRotation",
                ["RotationCenterMode"] = "Custom"
            });
        rotationCustomPivot["RotationCenterX"].EffectiveDisabled.Should().BeFalse();
        rotationCustomPivot["RotationCenterX"].EffectiveVisible.Should().BeTrue();
        rotationCustomPivot["RotationCenterX"].EffectiveIgnored.Should().BeFalse();
        rotationCustomPivot["RotationCenterX"].Constraint.SatisfiedByInputPorts.Should().Equal("RotationCenter");
        rotationCustomPivot["RotationCenterY"].EffectiveDisabled.Should().BeFalse();
        rotationCustomPivot["RotationCenterY"].EffectiveVisible.Should().BeTrue();
        rotationCustomPivot["RotationCenterY"].EffectiveIgnored.Should().BeFalse();
        rotationCustomPivot["RotationCenterY"].Constraint.SatisfiedByInputPorts.Should().Equal("RotationCenter");
    }

    [Fact]
    public void NormalizeAngle_ShouldEnforceHalfOpenSignedRange_AndFixIeee754BoundaryRounding()
    {
        // -1e-17 严禁因 +360 舍入越出右开上界 180.0
        var tinyNegative = PointCorrectionCore.NormalizeAngle(-1e-17);
        tinyNegative.Should().Be(-1e-17);
        tinyNegative.Should().BeGreaterOrEqualTo(-180.0);
        tinyNegative.Should().BeLessThan(180.0);

        // -0.0、±360.0 必须统一归一化为 +0.0（符号位为 0）
        foreach (var zeroEquivalent in new[] { 0.0, -0.0, 360.0, -360.0, 720.0, -720.0 })
        {
            var normalizedZero = PointCorrectionCore.NormalizeAngle(zeroEquivalent);
            BitConverter.DoubleToInt64Bits(normalizedZero).Should().Be(BitConverter.DoubleToInt64Bits(0.0));
        }

        // -180.0 保留为 -180.0；+180.0 及 ±540.0 折叠为 -180.0
        PointCorrectionCore.NormalizeAngle(-180.0).Should().Be(-180.0);
        PointCorrectionCore.NormalizeAngle(180.0).Should().Be(-180.0);
        PointCorrectionCore.NormalizeAngle(540.0).Should().Be(-180.0);
        PointCorrectionCore.NormalizeAngle(-540.0).Should().Be(-180.0);

        // 紧邻 ±180° 的单 ULP 边界与大角度（±1e9、±1e15、MaxValue）后置复核始终落在 [-180, 180)
        var boundaryInputs = new[]
        {
            Math.BitDecrement(-180.0),
            Math.BitIncrement(-180.0),
            Math.BitDecrement(180.0),
            Math.BitIncrement(180.0),
            -360.0 - 1e-17,
            360.0 - 1e-17,
            1e9,
            -1e9,
            1e15,
            -1e15,
            double.MaxValue,
            double.MinValue
        };

        foreach (var angle in boundaryInputs)
        {
            var normalized = PointCorrectionCore.NormalizeAngle(angle);
            normalized.Should().BeGreaterOrEqualTo(-180.0, $"angle={angle:R}");
            normalized.Should().BeLessThan(180.0, $"angle={angle:R}");
        }

        PointCorrectionCore.NormalizeAngle(1e9).Should().BeApproximately(-80.0, 1e-12);
        PointCorrectionCore.NormalizeAngle(-1e9).Should().BeApproximately(80.0, 1e-12);

        Assert.Throws<ArgumentOutOfRangeException>(() => PointCorrectionCore.NormalizeAngle(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointCorrectionCore.NormalizeAngle(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointCorrectionCore.NormalizeAngle(double.NegativeInfinity));
    }

    [Theory]
    [InlineData("Origin")]
    [InlineData("DetectedPoint")]
    [InlineData("ReferencePoint")]
    [InlineData("CustomParams")]
    [InlineData("CustomPort")]
    public void PivotKinematics_AllRotationCenterModes_ShouldSatisfyStageClosureAndGlobalMatrixIdentity(string scenario)
    {
        var det = new Position(120.0, 80.0);
        var refPt = new Position(150.0, 130.0);
        const double detectedAngle = 15.0;
        const double referenceAngle = 105.0; // Δθ = +90° (exact cos = 0, sin = 1 via SinCosPi)
        const double pixelSize = 0.25;

        var parameters = new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "TranslationRotation",
            ["OutputUnit"] = "mm",
            ["PixelSize"] = pixelSize
        };
        var inputs = new Dictionary<string, object>
        {
            ["DetectedPoint"] = det,
            ["ReferencePoint"] = refPt,
            ["DetectedAngle"] = detectedAngle,
            ["ReferenceAngle"] = referenceAngle
        };

        Position expectedPivot;
        switch (scenario)
        {
            case "Origin":
                parameters["RotationCenterMode"] = "Origin";
                expectedPivot = new Position(0.0, 0.0);
                break;
            case "DetectedPoint":
                parameters["RotationCenterMode"] = "DetectedPoint";
                expectedPivot = det;
                break;
            case "ReferencePoint":
                parameters["RotationCenterMode"] = "ReferencePoint";
                expectedPivot = refPt;
                break;
            case "CustomParams":
                parameters["RotationCenterMode"] = "Custom";
                parameters["RotationCenterX"] = 200.0;
                parameters["RotationCenterY"] = 50.0;
                expectedPivot = new Position(200.0, 50.0);
                break;
            default:
                parameters["RotationCenterMode"] = "Custom";
                parameters["RotationCenterX"] = "NaN"; // 动态端口提供时静态回退参数须被物理隔离
                parameters["RotationCenterY"] = "NaN";
                inputs["RotationCenter"] = new Position(200.0, 50.0);
                expectedPivot = new Position(200.0, 50.0);
                break;
        }

        var op = CreateOperator(parameters);
        PointCorrectionCore.TryCompute(op, inputs, out var res, out var err).Should().BeTrue(err);

        res.CorrectionAngle.Should().Be(90.0);
        res.EffectiveRotationCenter.X.Should().BeApproximately(expectedPivot.X, 1e-12);
        res.EffectiveRotationCenter.Y.Should().BeApproximately(expectedPivot.Y, 1e-12);
        res.TransformUnit.Should().Be("Pixel");

        var (sin, cos) = double.SinCosPi(res.CorrectionAngle / 180.0);

        // 闭环恒等式 1：det 绕有效旋转中心 C 先旋转 Δθ，再叠加平台像素位移 (CorrectionXPixel, CorrectionYPixel) === ref
        var detAfterRotateX = expectedPivot.X + ((cos * (det.X - expectedPivot.X)) - (sin * (det.Y - expectedPivot.Y)));
        var detAfterRotateY = expectedPivot.Y + ((sin * (det.X - expectedPivot.X)) + (cos * (det.Y - expectedPivot.Y)));
        (detAfterRotateX + res.CorrectionXPixel).Should().BeApproximately(refPt.X, 1e-12);
        (detAfterRotateY + res.CorrectionYPixel).Should().BeApproximately(refPt.Y, 1e-12);

        // 物理毫米补偿量 === 像素补偿量 * PixelSize
        res.CorrectionX.Should().BeApproximately(res.CorrectionXPixel * pixelSize, 1e-12);
        res.CorrectionY.Should().BeApproximately(res.CorrectionYPixel * pixelSize, 1e-12);

        // 闭环恒等式 2：全局 2x3 像素矩阵 M * [det.X, det.Y, 1]^T === ref（在所有旋转中心模式下恒成立）
        var m = res.TransformMatrix;
        var mappedDetX = (m[0][0] * det.X) + (m[0][1] * det.Y) + m[0][2];
        var mappedDetY = (m[1][0] * det.X) + (m[1][1] * det.Y) + m[1][2];
        mappedDetX.Should().BeApproximately(refPt.X, 1e-12);
        mappedDetY.Should().BeApproximately(refPt.Y, 1e-12);

        // 闭环恒等式 3：M[:, 2] === Δt_pivot + (I - R) * C
        var expectedGlobalTx = res.CorrectionXPixel + (expectedPivot.X - ((cos * expectedPivot.X) - (sin * expectedPivot.Y)));
        var expectedGlobalTy = res.CorrectionYPixel + (expectedPivot.Y - ((sin * expectedPivot.X) + (cos * expectedPivot.Y)));
        m[0][2].Should().BeApproximately(expectedGlobalTx, 1e-12);
        m[1][2].Should().BeApproximately(expectedGlobalTy, 1e-12);

        if (scenario == "Origin")
        {
            res.CorrectionXPixel.Should().BeApproximately(m[0][2], 1e-12);
            res.CorrectionYPixel.Should().BeApproximately(m[1][2], 1e-12);
        }
        else if (scenario == "DetectedPoint")
        {
            // 绕实测点自身旋转后仅需平移 ref - det = (30, 50) px
            res.CorrectionXPixel.Should().BeApproximately(30.0, 1e-12);
            res.CorrectionYPixel.Should().BeApproximately(50.0, 1e-12);
        }
    }

    [Fact]
    public void TargetPoints_LargeCoordinateLocalAnchor_ShouldAvoidCatastrophicCancellation_AndSupportMultiFormatPointLists()
    {
        // 大坐标场景：det 与 target 均在 1e8 附近，ref 在原点附近 (10, 20)，旋转 90°。
        // 若按全局矩阵 R * target + (ref - R * det) 计算，1e8 量级相减会损失约 8 位有效数字（误差 ~1.5e-8）；
        // 以 det 为局部锚点 R * (target - det) + ref 计算 (3, 4) 旋转 90° -> (-4, 3) + (10, 20) = (6, 23)，精度达 1e-15。
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "TranslationRotation",
            ["RotationCenterMode"] = "DetectedPoint"
        });

        var inputs = new Dictionary<string, object>
        {
            ["DetectedPoint"] = new Position(1e8, 1e8),
            ["ReferencePoint"] = new Position(10.0, 20.0),
            ["DetectedAngle"] = 0.0,
            ["ReferenceAngle"] = 90.0,
            ["TargetPoints"] = new object[]
            {
                new Position(1e8, 1e8),
                new Position(1e8 + 3.0, 1e8 + 4.0),
                new Dictionary<string, object> { ["x"] = 1e8 - 2.5, ["y"] = 1e8 + 1.25 }
            }
        };

        PointCorrectionCore.TryCompute(op, inputs, out var res, out var err).Should().BeTrue(err);
        res.CorrectedPoints.Should().HaveCount(3);
        res.CorrectedPoints[0].X.Should().BeApproximately(10.0, 1e-14);
        res.CorrectedPoints[0].Y.Should().BeApproximately(20.0, 1e-14);
        res.CorrectedPoints[1].X.Should().BeApproximately(6.0, 1e-14);
        res.CorrectedPoints[1].Y.Should().BeApproximately(23.0, 1e-14);
        res.CorrectedPoints[2].X.Should().BeApproximately(8.75, 1e-14);
        res.CorrectedPoints[2].Y.Should().BeApproximately(17.5, 1e-14);

        // JSON 点集字符串解析验证
        PointCorrectionCore.TryParsePointList("""[{"x": 1.5, "y": -2.5}, [3.0, 4.0]]""", "TargetPoints", out var jsonList, out var jsonErr)
            .Should().BeTrue(jsonErr);
        jsonList.Should().Equal(new PointCorrectionPoint2D(1.5, -2.5), new PointCorrectionPoint2D(3.0, 4.0));

        // 畸形点集输入必须严格失败关闭（拒绝单点字典、单点数组 [1, 2]、普通字符串或含 NaN 元素）
        var badLists = new object[]
        {
            "10, 20",
            "[10, 20]",
            new Dictionary<string, object> { ["X"] = 1.0, ["Y"] = 2.0 },
            new[] { 1.0, 2.0 },
            new object[] { new Position(1.0, 2.0), new Position(double.NaN, 3.0) }
        };

        foreach (var badList in badLists)
        {
            PointCorrectionCore.TryParsePointList(badList, "TargetPoints", out _, out var listErr)
                .Should().BeFalse();
            listErr.Should().Contain("TargetPoints");
        }
    }

    [Fact]
    public void ConditionalParameterPhysicalIsolation_AndSatisfiedByInputPorts_ShouldMatchStaticAndRuntimeContracts()
    {
        // 1. OutputUnit == Pixel 时彻底物理隔离非法 PixelSize（静态校验与执行期均不阻断）
        var pixelOpWithBadPixelSize = CreateOperator(new Dictionary<string, object?>
        {
            ["OutputUnit"] = "Pixel",
            ["PixelSize"] = -999.0
        });
        PointCorrectionCore.ValidateParameters(pixelOpWithBadPixelSize).IsValid.Should().BeTrue();
        PointCorrectionCore.TryCompute(
                pixelOpWithBadPixelSize,
                new Dictionary<string, object>
                {
                    ["DetectedPoint"] = new Position(1.0, 2.0),
                    ["ReferencePoint"] = new Position(4.0, 6.0)
                },
                out var pixelRes,
                out var pixelErr)
            .Should().BeTrue(pixelErr);
        pixelRes.CorrectionX.Should().Be(3.0);
        pixelRes.CorrectionY.Should().Be(4.0);

        // 2. OutputUnit == mm 时严格拦截非法 PixelSize
        var mmOpWithBadPixelSize = CreateOperator(new Dictionary<string, object?>
        {
            ["OutputUnit"] = "mm",
            ["PixelSize"] = 0.0
        });
        PointCorrectionCore.ValidateParameters(mmOpWithBadPixelSize).IsValid.Should().BeFalse();

        // 3. TranslationOnly 模式下彻底物理隔离 RotationCenterMode、RotationCenterX/Y 与 RotationCenter 端口
        var translationOpWithStalePivot = CreateOperator(new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "TranslationOnly",
            ["RotationCenterMode"] = "InvalidPivotMode",
            ["RotationCenterX"] = "NaN",
            ["RotationCenterY"] = true
        });
        PointCorrectionCore.ValidateParameters(translationOpWithStalePivot).IsValid.Should().BeTrue();
        PointCorrectionCore.TryCompute(
                translationOpWithStalePivot,
                new Dictionary<string, object>
                {
                    ["DetectedPoint"] = new Position(10.0, 20.0),
                    ["ReferencePoint"] = new Position(15.0, 30.0),
                    ["RotationCenter"] = "malformed-unused-pivot"
                },
                out var transRes,
                out var transErr)
            .Should().BeTrue(transErr);
        transRes.CorrectionX.Should().Be(5.0);
        transRes.CorrectionY.Should().Be(10.0);

        // 4. TranslationRotation + Custom 模式下：静态 ValidateParameters 绝不拦截声明了 SatisfiedByInputPorts 的 RotationCenterX/Y，
        //    但执行期未连入 RotationCenter 端口时必须失败关闭；连入畸形 RotationCenter 端口时也绝不静默回退到参数。
        var customPivotPendingParamOp = CreateOperator(new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "TranslationRotation",
            ["RotationCenterMode"] = "Custom",
            ["RotationCenterX"] = "<pending>",
            ["RotationCenterY"] = "NaN"
        });
        PointCorrectionCore.ValidateParameters(customPivotPendingParamOp).IsValid.Should().BeTrue();

        PointCorrectionCore.TryCompute(
                customPivotPendingParamOp,
                new Dictionary<string, object>
                {
                    ["DetectedPoint"] = new Position(0.0, 0.0),
                    ["ReferencePoint"] = new Position(1.0, 1.0)
                },
                out _,
                out var unwiredCustomErr)
            .Should().BeFalse();
        unwiredCustomErr.Should().Contain("RotationCenterX");

        var customPivotValidParamOp = CreateOperator(new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "TranslationRotation",
            ["RotationCenterMode"] = "Custom",
            ["RotationCenterX"] = 10.0,
            ["RotationCenterY"] = 20.0
        });
        PointCorrectionCore.TryCompute(
                customPivotValidParamOp,
                new Dictionary<string, object>
                {
                    ["DetectedPoint"] = new Position(0.0, 0.0),
                    ["ReferencePoint"] = new Position(1.0, 1.0),
                    ["RotationCenter"] = "bad-port-payload"
                },
                out _,
                out var malformedPortErr)
            .Should().BeFalse();
        malformedPortErr.Should().Contain("RotationCenter");
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void CultureInvariance_ShouldRejectThousandsComma_Bool_NonFinite_AndFormatDistanceWithInvariantDot(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            PointCorrectionCore.TryParseFiniteDouble("12,345", out _).Should().BeFalse();
            PointCorrectionCore.TryParseFiniteDouble(true, out _).Should().BeFalse();
            PointCorrectionCore.TryParseFiniteDouble(false, out _).Should().BeFalse();
            PointCorrectionCore.TryParseFiniteDouble(double.NaN, out _).Should().BeFalse();
            PointCorrectionCore.TryParseFiniteDouble(double.PositiveInfinity, out _).Should().BeFalse();
            PointCorrectionCore.TryParseFiniteDouble("12.345", out var parsed).Should().BeTrue();
            parsed.Should().BeApproximately(12.345, 1e-12);

            var pointFormats = new object[]
            {
                new Position(12.5, -34.25),
                new Point(12, -34),
                new Point2f(12.5f, -34.25f),
                new Point2d(12.5, -34.25),
                new Vector2(12.5f, -34.25f),
                (12.5, -34.25),
                new[] { 12.5, -34.25 },
                new Hashtable { ["x"] = "12.5", ["Y"] = -34.25m },
                new ReadOnlyDictionary<string, object>(new Dictionary<string, object> { ["X"] = 12.5, ["y"] = "-34.25" }),
                "(12.5, -34.25)",
                "[12.5, -34.25]",
                """{"X": 12.5, "Y": -34.25}"""
            };

            foreach (var raw in pointFormats)
            {
                PointCorrectionCore.TryParsePoint(raw, "DetectedPoint", out var pt, out var ptErr)
                    .Should().BeTrue($"type={raw.GetType().Name}, err={ptErr}");
                if (raw is Point)
                {
                    pt.X.Should().Be(12.0);
                    pt.Y.Should().Be(-34.0);
                }
                else
                {
                    pt.X.Should().BeApproximately(12.5, 1e-6);
                    pt.Y.Should().BeApproximately(-34.25, 1e-6);
                }
            }

            // MaxAllowedDistance 超限报错在逗号小数区域下仍必须保持 InvariantCulture 小数点格式（如 Distance=5.000000）
            var op = CreateOperator(new Dictionary<string, object?>
            {
                ["OutputUnit"] = "mm",
                ["PixelSize"] = "0.5",
                ["MaxAllowedDistance"] = "4.0"
            });
            PointCorrectionCore.TryCompute(
                    op,
                    new Dictionary<string, object>
                    {
                        ["DetectedPoint"] = new Position(0.0, 0.0),
                        ["ReferencePoint"] = new Position(10.0, 0.0)
                    },
                    out _,
                    out var distErr)
                .Should().BeFalse();
            distErr.Should().Contain("Distance=5.000000");
            distErr.Should().Contain("MaxAllowedDistance=4.000000");
        });
    }

    [Fact]
    public void Cancellation_ShouldPropagateOperationCanceledExceptionWithoutSwallowing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var op = CreateOperator();
        var inputs = new Dictionary<string, object>
        {
            ["DetectedPoint"] = new Position(0.0, 0.0),
            ["ReferencePoint"] = new Position(1.0, 1.0),
            ["TargetPoints"] = new[] { new Position(2.0, 3.0) }
        };

        Assert.Throws<OperationCanceledException>(() =>
            PointCorrectionCore.TryCompute(op, inputs, out _, out _, cts.Token));
    }

    private static Dictionary<string, OperatorParameterConstraintState> ResolveStateMap(
        OperatorMetadata metadata,
        IReadOnlyDictionary<string, object?> values) =>
        OperatorParameterConstraintEvaluator.ResolveStates(metadata, values)
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

    private static Operator CreateOperator(IReadOnlyDictionary<string, object?>? parameters = null)
    {
        var op = new Operator("PointCorrection", OperatorType.PointCorrection, 0, 0);
        if (parameters is not null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value!));
            }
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
}
