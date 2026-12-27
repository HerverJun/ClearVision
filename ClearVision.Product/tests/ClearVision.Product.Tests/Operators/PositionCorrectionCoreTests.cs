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
public sealed class PositionCorrectionCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareVersion110_GenerationDependency_PureScalarPorts_AndSingleParameterCnfRules()
    {
        var operatorType = typeof(PositionCorrectionOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(PositionCorrectionCore));

        var ruleAttributes = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        ruleAttributes.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(group => group.Count() == 1, "each parameter must declare at most one CNF rule");

        var scannedMetadata = new OperatorFactory().GetMetadata(OperatorType.PositionCorrection)!;
        scannedMetadata.InputPorts.Select(p => p.Name)
            .Should().Equal("ReferencePoint", "BasePoint", "RoiX", "RoiY");
        scannedMetadata.OutputPorts.Select(p => p.Name)
            .Should().Equal(
                "CorrectedX",
                "CorrectedY",
                "OffsetX",
                "OffsetY",
                "Angle",
                "AppliedOffsetX",
                "AppliedOffsetY",
                "TransformMatrix",
                "RotationCenter",
                "CompensationMode");
        scannedMetadata.InputPorts.Should().NotContain(p => p.DataType == PortDataType.Image);
        scannedMetadata.OutputPorts.Should().NotContain(p => p.DataType == PortDataType.Image);

        var translationStates = OperatorParameterConstraintEvaluator
            .ResolveStates(scannedMetadata, new Dictionary<string, object?> { ["CorrectionMode"] = "Translation" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        translationStates["ReferenceAngle"].EffectiveDisabled.Should().BeTrue();
        translationStates["ReferenceAngle"].EffectiveVisible.Should().BeFalse();
        translationStates["ReferenceAngle"].EffectiveIgnored.Should().BeTrue();
        translationStates["ReferenceAngle"].EffectiveRequired.Should().BeFalse();
        translationStates["CurrentAngle"].EffectiveDisabled.Should().BeTrue();
        translationStates["CurrentAngle"].EffectiveVisible.Should().BeFalse();
        translationStates["CurrentAngle"].EffectiveIgnored.Should().BeTrue();
        translationStates["CurrentAngle"].EffectiveRequired.Should().BeFalse();

        OperatorParameterConstraintEvaluator.Validate(
                scannedMetadata,
                new Dictionary<string, object?>
                {
                    ["CorrectionMode"] = "Translation",
                    ["ReferenceAngle"] = "<pending>",
                    ["CurrentAngle"] = "<pending>"
                })
            .Should().BeEmpty();

        var rotationStates = OperatorParameterConstraintEvaluator
            .ResolveStates(scannedMetadata, new Dictionary<string, object?> { ["CorrectionMode"] = "TranslationRotation" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        rotationStates["ReferenceAngle"].EffectiveDisabled.Should().BeFalse();
        rotationStates["ReferenceAngle"].EffectiveVisible.Should().BeTrue();
        rotationStates["ReferenceAngle"].EffectiveIgnored.Should().BeFalse();
        rotationStates["CurrentAngle"].EffectiveDisabled.Should().BeFalse();
        rotationStates["CurrentAngle"].EffectiveVisible.Should().BeTrue();
        rotationStates["CurrentAngle"].EffectiveIgnored.Should().BeFalse();
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void MultiFormatParsing_UnderCommaDecimalCultures_ShouldUseInvariantCultureAndRejectLocaleTraps(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            var pointCases = new object[]
            {
                new Position(12.5, -34.25),
                new Point(12, -34),
                new Point2f(12.5f, -34.25f),
                new Point2d(12.5, -34.25),
                new Vector2(12.5f, -34.25f),
                (12.5, -34.25),
                new[] { 12.5, -34.25 },
                new Dictionary<string, object> { ["x"] = "12.5", ["y"] = -34.25 },
                new ReadOnlyDictionary<string, object>(new Dictionary<string, object> { ["X"] = 12.5m, ["Y"] = "-34.25" }),
                new Hashtable { ["X"] = 12.5, ["Y"] = -34.25 },
                JsonDocument.Parse("""{"x": 12.5, "Y": "-34.25"}""").RootElement.Clone(),
                JsonDocument.Parse("""[12.5, -34.25]""").RootElement.Clone(),
                JsonDocument.Parse(""" "(12.5, -34.25)" """).RootElement.Clone(),
                "(12.5, -34.25)",
                "[12.5, -34.25]",
                " 12.5 , -34.25 "
            };

            foreach (var rawPoint in pointCases)
            {
                PositionCorrectionCore.TryParsePoint(rawPoint, "ReferencePoint", out var parsed, out var err)
                    .Should().BeTrue($"payload of type {rawPoint.GetType().Name} should parse under {cultureName}, error={err}");
                if (rawPoint is Point)
                {
                    parsed.X.Should().Be(12.0);
                    parsed.Y.Should().Be(-34.0);
                }
                else
                {
                    parsed.X.Should().BeApproximately(12.5, 1e-6);
                    parsed.Y.Should().BeApproximately(-34.25, 1e-6);
                }
            }

            // 回归验证：在 de-DE/tr-TR 下标量 12.5 的 ToString() 为 "12,5"，绝不能被误拆成二维点 (12, 5)
            PositionCorrectionCore.TryParsePoint(12.5, "ReferencePoint", out _, out _)
                .Should().BeFalse("a scalar double must never be split on locale decimal comma into a 2D point");

            // 回归验证：严禁将含逗号的欧式小数字符串 "12,345" 按千分位误解析为 12345.0
            PositionCorrectionCore.TryParseFiniteDouble("12,345", out _)
                .Should().BeFalse("comma must not be treated as thousands separator");
            PositionCorrectionCore.TryParseFiniteDouble("12.345", out var invariantScalar)
                .Should().BeTrue();
            invariantScalar.Should().BeApproximately(12.345, 1e-12);

            var op = CreateOperator(new Dictionary<string, object?>
            {
                ["CorrectionMode"] = "TranslationRotation",
                ["ReferenceAngle"] = "45.5",
                ["CurrentAngle"] = "-44.5"
            });
            var inputs = new Dictionary<string, object>
            {
                ["ReferencePoint"] = "(100.5, 200.25)",
                ["BasePoint"] = new Hashtable { ["x"] = "50.5", ["y"] = "100.25" },
                ["RoiX"] = "53.5",
                ["RoiY"] = "100.25"
            };

            PositionCorrectionCore.TryCompute(op, inputs, out var comp, out var computeErr)
                .Should().BeTrue(computeErr);
            comp.Angle.Should().BeApproximately(90.0, 1e-12);
            comp.ExactCorrectedX.Should().BeApproximately(100.5, 1e-12);
            comp.ExactCorrectedY.Should().BeApproximately(203.25, 1e-12);
            comp.CorrectedX.Should().Be(100);
            comp.CorrectedY.Should().Be(203);
        });
    }

    [Fact]
    public void InvalidPayloads_Bool_NonFinite_IncompleteDictionaries_AndMalformedStrings_ShouldFailClosed()
    {
        var invalidScalars = new object?[]
        {
            null,
            true,
            false,
            double.NaN,
            double.PositiveInfinity,
            double.NegativeInfinity,
            float.NaN,
            float.PositiveInfinity,
            float.NegativeInfinity,
            "",
            "   ",
            "NaN",
            "Infinity",
            "-Infinity",
            "abc",
            JsonDocument.Parse("true").RootElement.Clone(),
            JsonDocument.Parse("null").RootElement.Clone(),
            JsonDocument.Parse("{}").RootElement.Clone(),
            JsonDocument.Parse("[1]").RootElement.Clone()
        };

        foreach (var badScalar in invalidScalars)
        {
            PositionCorrectionCore.TryParseFiniteDouble(badScalar, out _)
                .Should().BeFalse($"scalar '{badScalar ?? "null"}' must be rejected");
        }

        var invalidPoints = new object?[]
        {
            null,
            true,
            42,
            new Position(double.NaN, 0.0),
            new Position(0.0, double.PositiveInfinity),
            new Point2f(float.NegativeInfinity, 1.0f),
            new Point2d(1.0, double.NaN),
            "",
            "   ",
            "10",
            "10,20,30",
            "10,,20",
            "(10, 20]",
            "(10, 20",
            "10, NaN",
            new Dictionary<string, object> { ["X"] = 10.0 },
            new Dictionary<string, object?> { ["X"] = null, ["Y"] = 20.0 },
            new Dictionary<string, object> { ["X"] = true, ["Y"] = 20.0 },
            new Dictionary<string, object> { ["X"] = double.PositiveInfinity, ["Y"] = 20.0 },
            new Dictionary<string, object>(StringComparer.Ordinal) { ["X"] = 1.0, ["x"] = 2.0, ["Y"] = 3.0 },
            new Hashtable { ["X"] = null, ["Y"] = 20.0 },
            new Hashtable { ["X"] = 10.0 },
            JsonDocument.Parse("""{"X": 10}""").RootElement.Clone(),
            JsonDocument.Parse("""{"X": null, "Y": 20}""").RootElement.Clone(),
            JsonDocument.Parse("""{"X": true, "Y": 20}""").RootElement.Clone(),
            JsonDocument.Parse("""[10, 20, 30]""").RootElement.Clone()
        };

        foreach (var badPoint in invalidPoints)
        {
            PositionCorrectionCore.TryParsePoint(badPoint, "ReferencePoint", out _, out _)
                .Should().BeFalse($"point payload '{badPoint ?? "null"}' must be rejected");
        }
    }

    [Fact]
    public void TranslationMode_ShouldCompletelyIsolateHiddenAngleParametersAndAngleInputs()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "Translation",
            ["ReferenceAngle"] = "corrupted_hidden_angle",
            ["CurrentAngle"] = 9999.0
        });

        PositionCorrectionCore.ValidateParameters(op).IsValid.Should().BeTrue();

        var inputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(30.0, 50.0),
            ["BasePoint"] = new Position(10.0, 20.0),
            ["RoiX"] = 5,
            ["RoiY"] = 8,
            ["BaseAngle"] = "invalid_unused_base_angle",
            ["CurrentAngle"] = double.PositiveInfinity
        };

        PositionCorrectionCore.TryCompute(op, inputs, out var result, out var error)
            .Should().BeTrue(error);
        result.CanonicalCompensationMode.Should().Be("Translation");
        result.Angle.Should().Be(0.0);
        result.CorrectedX.Should().Be(25);
        result.CorrectedY.Should().Be(38);
        result.OffsetX.Should().Be(20.0);
        result.OffsetY.Should().Be(30.0);
        result.AppliedOffsetX.Should().Be(20.0);
        result.AppliedOffsetY.Should().Be(30.0);
    }

    [Fact]
    public void FallbackAndDynamicOverrides_ShouldPassStaticValidationForPortOverridableRoi_AndFailClosedWhenActiveTierInvalid()
    {
        // 1. RoiX / RoiY 可由输入端口在运行期提供：静态 ValidateParameters 不拦截，运行期端口已连入时隔离坏回退参数，未连端口时失败关闭
        var opWithBrokenRoiFallback = CreateOperator(new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "Translation",
            ["RoiX"] = "broken_fallback_roix",
            ["RoiY"] = "NaN"
        });

        PositionCorrectionCore.ValidateParameters(opWithBrokenRoiFallback).IsValid.Should().BeTrue();

        var connectedRoiInputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(25, 35),
            ["BasePoint"] = new Position(10, 15),
            ["RoiX"] = 100,
            ["RoiY"] = 200
        };
        PositionCorrectionCore.TryCompute(opWithBrokenRoiFallback, connectedRoiInputs, out var connectedResult, out var connectedErr)
            .Should().BeTrue(connectedErr);
        connectedResult.CorrectedX.Should().Be(115);
        connectedResult.CorrectedY.Should().Be(220);

        var unconnectedRoiInputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(25, 35),
            ["BasePoint"] = new Position(10, 15)
        };
        PositionCorrectionCore.TryCompute(opWithBrokenRoiFallback, unconnectedRoiInputs, out _, out var missingPortErr)
            .Should().BeFalse();
        missingPortErr.Should().Contain("RoiX");

        // 2. 显式传入非法 RoiX 端口值时必须失败关闭，严禁静默回退到 0.0
        var invalidPortRoiInputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(25, 35),
            ["BasePoint"] = new Position(10, 15),
            ["RoiX"] = "not-a-number"
        };
        PositionCorrectionCore.TryCompute(CreateOperator(), invalidPortRoiInputs, out _, out var badPortRoiErr)
            .Should().BeFalse();
        badPortRoiErr.Should().Contain("RoiX");

        // 3. TranslationRotation 模式下角度优先级 BaseAngle > CurrentAngle(input) > CurrentAngle(param)，高层级激活时严格失败关闭并隔离低层级
        var opRotation = CreateOperator(new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "translationrotation",
            ["ReferenceAngle"] = 90.0,
            ["CurrentAngle"] = "broken_overridden_param"
        });
        var baseAngleOverrideInputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(10, 10),
            ["BasePoint"] = new Position(5, 5),
            ["RoiX"] = 8,
            ["RoiY"] = 5,
            ["BaseAngle"] = 0.0,
            ["CurrentAngle"] = "broken_lower_priority_input"
        };
        PositionCorrectionCore.TryCompute(opRotation, baseAngleOverrideInputs, out var rotComp, out var rotErr)
            .Should().BeTrue(rotErr);
        rotComp.CanonicalCompensationMode.Should().Be("TranslationRotation");
        rotComp.CorrectedX.Should().Be(10);
        rotComp.CorrectedY.Should().Be(13);

        var brokenBaseAngleInputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(10, 10),
            ["BasePoint"] = new Position(5, 5),
            ["BaseAngle"] = double.NaN,
            ["CurrentAngle"] = 0.0
        };
        PositionCorrectionCore.TryCompute(
                CreateOperator(new Dictionary<string, object?> { ["CorrectionMode"] = "TranslationRotation", ["ReferenceAngle"] = 90.0 }),
                brokenBaseAngleInputs,
                out _,
                out var baseAngleErr)
            .Should().BeFalse();
        baseAngleErr.Should().Contain("BaseAngle");

        // 4. 越界 ReferenceAngle（如 405° > 360°）必须在静态与运行期均失败关闭，严禁静默截断为 360°
        var outOfRangeAngleOp = CreateOperator(new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "TranslationRotation",
            ["ReferenceAngle"] = 405.0
        });
        PositionCorrectionCore.ValidateParameters(outOfRangeAngleOp).IsValid.Should().BeFalse();
        PositionCorrectionCore.TryCompute(outOfRangeAngleOp, unconnectedRoiInputs, out _, out var rangeErr)
            .Should().BeFalse();
        rangeErr.Should().Contain("ReferenceAngle");
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(360.0, 0.0)]
    [InlineData(-360.0, 0.0)]
    [InlineData(180.0, -180.0)]
    [InlineData(-180.0, -180.0)]
    [InlineData(540.0, -180.0)]
    [InlineData(-540.0, -180.0)]
    [InlineData(900.0, -180.0)]
    [InlineData(-900.0, -180.0)]
    [InlineData(270.0, -90.0)]
    [InlineData(-270.0, 90.0)]
    [InlineData(179.999999999, 179.999999999)]
    [InlineData(-179.999999999, -179.999999999)]
    public void NormalizeAngle_ShouldFoldDeterministicallyIntoHalfOpenInterval_AndCanonicalizeNegativeZero(
        double inputDegrees,
        double expectedDegrees)
    {
        var actual = PositionCorrectionCore.NormalizeAngle(inputDegrees);
        actual.Should().BeGreaterThanOrEqualTo(-180.0);
        actual.Should().BeLessThan(180.0);
        actual.Should().BeApproximately(expectedDegrees, 1e-12);

        if (expectedDegrees == 0.0)
        {
            BitConverter.DoubleToInt64Bits(actual).Should().Be(0L, "normalized zero must never be -0.0");
        }
    }

    [Fact]
    public void NormalizeAngle_SubUlpJitterAndNegativeZero_ShouldNeverEmitPositive180OrNegativeZeroBits()
    {
        var negativeZero = BitConverter.Int64BitsToDouble(unchecked((long)0x8000000000000000UL));
        BitConverter.DoubleToInt64Bits(PositionCorrectionCore.NormalizeAngle(negativeZero)).Should().Be(0L);

        var jitterSamples = new[]
        {
            Math.BitDecrement(180.0),
            180.0,
            Math.BitIncrement(180.0),
            Math.BitDecrement(-180.0),
            -180.0,
            Math.BitIncrement(-180.0),
            Math.BitDecrement(540.0),
            Math.BitIncrement(-540.0),
            180.0 + 1e-12,
            -180.0 - 1e-12,
            -1e-16
        };

        foreach (var sample in jitterSamples)
        {
            var normalized = PositionCorrectionCore.NormalizeAngle(sample);
            normalized.Should().BeGreaterThanOrEqualTo(-180.0, $"sample={sample:G17}");
            normalized.Should().BeLessThan(180.0, $"sample={sample:G17} must stay strictly below +180");
        }

        Action actNaN = () => PositionCorrectionCore.NormalizeAngle(double.NaN);
        actNaN.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(90.0, 0.0)]
    [InlineData(-90.0, 0.0)]
    [InlineData(180.0, 0.0)]
    [InlineData(270.0, -270.0)]
    [InlineData(67.5, -22.5)]
    [InlineData(-37.25, 19.75)]
    public void RigidTransformMatrix_AndCompositePoseOutputs_ShouldMaintainDoublePrecisionSelfConsistency(
        double referenceAngle,
        double currentAngle)
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["CorrectionMode"] = "TranslationRotation",
            ["ReferenceAngle"] = referenceAngle,
            ["CurrentAngle"] = currentAngle
        });

        var basePoint = new Position(120.25, -45.75);
        var referencePoint = new Position(310.5, 88.125);
        const double roiX = 245.625;
        const double roiY = 19.375;

        var inputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = referencePoint,
            ["BasePoint"] = basePoint,
            ["RoiX"] = roiX,
            ["RoiY"] = roiY
        };

        PositionCorrectionCore.TryCompute(op, inputs, out var comp, out var error)
            .Should().BeTrue(error);

        var m = comp.TransformMatrix;
        m.Should().HaveCount(2);
        m[0].Should().HaveCount(3);
        m[1].Should().HaveCount(3);

        // 1. 刚性正交性：R^T * R = I, det(R) = +1
        var det = (m[0][0] * m[1][1]) - (m[0][1] * m[1][0]);
        det.Should().BeApproximately(1.0, 1e-15);

        // 2. 旋转中心映射真值：M * [BasePoint, 1]^T == ReferencePoint
        var mappedBaseX = (m[0][0] * basePoint.X) + (m[0][1] * basePoint.Y) + m[0][2];
        var mappedBaseY = (m[1][0] * basePoint.X) + (m[1][1] * basePoint.Y) + m[1][2];
        mappedBaseX.Should().BeApproximately(referencePoint.X, 1e-11);
        mappedBaseY.Should().BeApproximately(referencePoint.Y, 1e-11);

        // 3. ROI 变换真值与 AppliedOffset / CorrectedX/Y 自洽性
        var mappedRoiX = (m[0][0] * roiX) + (m[0][1] * roiY) + m[0][2];
        var mappedRoiY = (m[1][0] * roiX) + (m[1][1] * roiY) + m[1][2];
        mappedRoiX.Should().BeApproximately(comp.ExactCorrectedX, 1e-11);
        mappedRoiY.Should().BeApproximately(comp.ExactCorrectedY, 1e-11);

        comp.AppliedOffsetX.Should().BeApproximately(comp.ExactCorrectedX - roiX, 1e-12);
        comp.AppliedOffsetY.Should().BeApproximately(comp.ExactCorrectedY - roiY, 1e-12);
        comp.CorrectedX.Should().Be((int)Math.Round(comp.ExactCorrectedX, MidpointRounding.ToEven));
        comp.CorrectedY.Should().Be((int)Math.Round(comp.ExactCorrectedY, MidpointRounding.ToEven));

        // 4. 90° 等正交角必须精确归零，无 6.12e-17 残差
        if (Math.Abs(comp.Angle) == 90.0)
        {
            m[0][0].Should().Be(0.0);
            m[1][1].Should().Be(0.0);
        }
    }

    [Fact]
    public void ExtremeCoordinates_ExceedingInt32OrDoubleBounds_ShouldFailClosedWithoutWrappingToIntMinValue()
    {
        var op = CreateOperator(new Dictionary<string, object?> { ["CorrectionMode"] = "Translation" });

        // 超过 Int32.MaxValue (2,147,483,647)：旧版 (int)Math.Round(2.6e9) 会静默溢出为 int.MinValue (-2147483648)
        var intOverflowInputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(2_000_000_000.0, 10.0),
            ["BasePoint"] = new Position(-500_000_000.0, 10.0),
            ["RoiX"] = 200_000_000.0,
            ["RoiY"] = 0.0
        };
        PositionCorrectionCore.TryCompute(op, intOverflowInputs, out _, out var intOverflowErr)
            .Should().BeFalse();
        intOverflowErr.Should().Contain("CorrectedX").And.Contain("Int32");

        var negativeIntOverflowInputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(0.0, -2_000_000_000.0),
            ["BasePoint"] = new Position(0.0, 500_000_000.0),
            ["RoiX"] = 0.0,
            ["RoiY"] = -200_000_000.0
        };
        PositionCorrectionCore.TryCompute(op, negativeIntOverflowInputs, out _, out var negOverflowErr)
            .Should().BeFalse();
        negOverflowErr.Should().Contain("CorrectedY").And.Contain("Int32");

        // Double 减法溢出为 +Infinity
        var doubleOverflowInputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(double.MaxValue, 0.0),
            ["BasePoint"] = new Position(-double.MaxValue, 0.0)
        };
        PositionCorrectionCore.TryCompute(op, doubleOverflowInputs, out _, out var doubleOverflowErr)
            .Should().BeFalse();
        doubleOverflowErr.Should().Contain("overflowed");

        // Int32 边界内最大合法值正常通过
        PositionCorrectionCore.TryRoundCoordinateToInt32(int.MaxValue, "CorrectedX", out var maxInt, out _)
            .Should().BeTrue();
        maxInt.Should().Be(int.MaxValue);
        PositionCorrectionCore.TryRoundCoordinateToInt32(int.MinValue, "CorrectedY", out var minInt, out _)
            .Should().BeTrue();
        minInt.Should().Be(int.MinValue);
    }

    private static Operator CreateOperator(Dictionary<string, object?>? parameters = null)
    {
        var op = new Operator("PositionCorrection", OperatorType.PositionCorrection, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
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

    [Fact]
    public void TryCompute_TranslationRotation_DynamicReferenceAngleInputShouldOverrideStaticParameter()
    {
        var op = new Operator("pc_dynamic_ref_angle", OperatorType.PositionCorrection, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "CorrectionMode", "CorrectionMode", "", "enum", "TranslationRotation"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "ReferenceAngle", "ReferenceAngle", "", "double", 0.0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "CurrentAngle", "CurrentAngle", "", "double", 10.0));

        var inputs = new Dictionary<string, object>
        {
            ["ReferencePoint"] = new Position(100.0, 100.0),
            ["BasePoint"] = new Position(100.0, 100.0),
            ["ReferenceAngle"] = 40.0
        };

        var ok = PositionCorrectionCore.TryCompute(op, inputs, out var computation, out var error);

        ok.Should().BeTrue(error);
        computation.Angle.Should().BeApproximately(30.0, 1e-9);
    }
}
