using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PointAlignmentCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareGenerationDependency_RequiredContracts_AndLocalizedDescriptions()
    {
        var operatorType = typeof(PointAlignmentOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Description.Should().Contain("像素空间");
        meta.Description.Should().Contain("标定");

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(PointAlignmentCore));

        var inputPorts = operatorType
            .GetCustomAttributes<InputPortAttribute>(inherit: false)
            .Select(attr => attr.Name)
            .ToArray();
        inputPorts.Should().Contain(["CurrentPoint", "ReferencePoint", "CurrentPoints", "ReferencePoints"]);

        var outputPorts = operatorType
            .GetCustomAttributes<OutputPortAttribute>(inherit: false)
            .Select(attr => attr.Name)
            .ToArray();
        outputPorts.Should().Contain([
            "OffsetX", "OffsetY", "Distance", "TranslationX", "TranslationY",
            "RotationDeg", "Scale", "RmsResidual", "MaxResidual",
            "TransformMatrix", "AlignedPoints", "PointCount",
            "IsCollinear", "IsReflectionDetected"
        ]);

        var parameters = operatorType
            .GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .Select(attr => attr.Name)
            .ToArray();
        parameters.Should().Contain(["OutputUnit", "PixelSize", "TransformModel", "RejectCollinear"]);
    }

    [Fact]
    public void TryRegisterPointSets_Rigid_ShouldRecoverExactRotationTranslationAndZeroResidual()
    {
        var source = new List<PointAlignmentPoint2D>
        {
            new(10.0, 20.0),
            new(50.0, 20.0),
            new(50.0, 45.0),
            new(18.0, 55.0),
            new(5.0, 35.0)
        };

        const double expectedAngleDeg = -37.25;
        const double expectedTx = 125.5;
        const double expectedTy = -64.25;
        var reference = ApplyTransform(source, scale: 1.0, angleDeg: expectedAngleDeg, tx: expectedTx, ty: expectedTy);

        var parameters = new PointAlignmentParameters(
            PointAlignmentOutputUnit.Pixel,
            "Pixel",
            PixelSize: 1.0,
            PointAlignmentTransformModel.Rigid,
            "Rigid",
            RejectCollinear: false);

        var ok = PointAlignmentCore.TryRegisterPointSets(source, reference, in parameters, out var result, out var error);

        ok.Should().BeTrue(error);
        result.PointCount.Should().Be(source.Count);
        result.Scale.Should().Be(1.0);
        result.RotationDeg.Should().BeApproximately(expectedAngleDeg, 1e-10);
        result.TranslationX.Should().BeApproximately(expectedTx, 1e-10);
        result.TranslationY.Should().BeApproximately(expectedTy, 1e-10);
        result.RmsResidual.Should().BeLessThan(1e-12);
        result.MaxResidual.Should().BeLessThan(1e-12);
        result.IsCollinear.Should().BeFalse();
        result.IsReflectionDetected.Should().BeFalse();
        result.RotationDeterminant.Should().BeApproximately(1.0, 1e-14);

        var m = result.TransformMatrix;
        var matrixDet = m[0][0] * m[1][1] - m[0][1] * m[1][0];
        matrixDet.Should().BeApproximately(1.0, 1e-13);

        for (var i = 0; i < source.Count; i++)
        {
            var mappedX = m[0][0] * source[i].X + m[0][1] * source[i].Y + m[0][2];
            var mappedY = m[1][0] * source[i].X + m[1][1] * source[i].Y + m[1][2];
            mappedX.Should().BeApproximately(reference[i].X, 1e-10);
            mappedY.Should().BeApproximately(reference[i].Y, 1e-10);
            result.AlignedPoints[i].X.Should().BeApproximately(reference[i].X, 1e-10);
            result.AlignedPoints[i].Y.Should().BeApproximately(reference[i].Y, 1e-10);
        }
    }

    [Fact]
    public void TryRegisterPointSets_Similarity_ShouldRecoverExactIsotropicScaleRotationAndMillimeterMetrics()
    {
        var source = new List<PointAlignmentPoint2D>
        {
            new(0.0, 0.0),
            new(30.0, 4.0),
            new(26.0, 22.0),
            new(-6.0, 18.0)
        };

        const double expectedScale = 2.35;
        const double expectedAngleDeg = 63.5;
        const double expectedTxPx = -42.0;
        const double expectedTyPx = 88.0;
        const double pixelSize = 0.05;
        var reference = ApplyTransform(source, expectedScale, expectedAngleDeg, expectedTxPx, expectedTyPx);

        var parameters = new PointAlignmentParameters(
            PointAlignmentOutputUnit.Millimeter,
            "mm",
            PixelSize: pixelSize,
            PointAlignmentTransformModel.Similarity,
            "Similarity",
            RejectCollinear: false);

        var ok = PointAlignmentCore.TryRegisterPointSets(source, reference, in parameters, out var result, out var error);

        ok.Should().BeTrue(error);
        result.Scale.Should().BeApproximately(expectedScale, 1e-12);
        result.RotationDeg.Should().BeApproximately(expectedAngleDeg, 1e-10);
        result.TranslationX.Should().BeApproximately(expectedTxPx * pixelSize, 1e-10);
        result.TranslationY.Should().BeApproximately(expectedTyPx * pixelSize, 1e-10);
        result.RmsResidual.Should().BeLessThan(1e-12);
        result.MaxResidual.Should().BeLessThan(1e-12);

        // TransformMatrix 与 AlignedPoints 始终保持像素空间定义
        result.TransformMatrix[0][2].Should().BeApproximately(expectedTxPx, 1e-10);
        result.TransformMatrix[1][2].Should().BeApproximately(expectedTyPx, 1e-10);
        var detLinear = result.TransformMatrix[0][0] * result.TransformMatrix[1][1] -
                        result.TransformMatrix[0][1] * result.TransformMatrix[1][0];
        detLinear.Should().BeApproximately(expectedScale * expectedScale, 1e-11);
    }

    [Fact]
    public void TryRegisterPointSets_WithMirroredTarget_ShouldEnforcePositiveDeterminantProperRotationAndOptimalSo2Minimum()
    {
        // 非对称 L 形点集：经 Y 轴镜像翻转后再施加旋转与平移
        var source = new List<PointAlignmentPoint2D>
        {
            new(0.0, 0.0),
            new(40.0, 0.0),
            new(40.0, 8.0),
            new(6.0, 8.0),
            new(6.0, 20.0),
            new(0.0, 20.0)
        };

        var mirrored = source.Select(p => new PointAlignmentPoint2D(p.X, -p.Y)).ToList();
        var reference = ApplyTransform(mirrored, scale: 1.4, angleDeg: 28.0, tx: 15.0, ty: -25.0);

        foreach (var model in new[] { PointAlignmentTransformModel.Rigid, PointAlignmentTransformModel.Similarity })
        {
            var parameters = new PointAlignmentParameters(
                PointAlignmentOutputUnit.Pixel,
                "Pixel",
                PixelSize: 1.0,
                model,
                model.ToString(),
                RejectCollinear: false);

            var ok = PointAlignmentCore.TryRegisterPointSets(source, reference, in parameters, out var result, out var error);

            ok.Should().BeTrue(error);
            result.IsReflectionDetected.Should().BeTrue();
            result.RotationDeterminant.Should().BeApproximately(1.0, 1e-14);
            result.Scale.Should().BeGreaterThan(0.0);
            result.RmsResidual.Should().BeGreaterThan(1.0); // 镜像不可被真旋转消除，残差忠实反映反射失配

            var m = result.TransformMatrix;
            var linearDet = m[0][0] * m[1][1] - m[0][1] * m[1][0];
            linearDet.Should().BeGreaterThan(0.0, "Kabsch-Umeyama must strictly constrain R in SO(2) and never emit a reflection matrix with det < 0");
            linearDet.Should().BeApproximately(result.Scale * result.Scale, 1e-12);

            // 数值微扰检验：在 SO(2) 空间对旋转角做任意微扰，RMS 残差必须严格不小于当前最优解
            var optimalRms = result.RmsResidual;
            foreach (var deltaDeg in new[] { -5.0, -0.5, -0.01, 0.01, 0.5, 5.0 })
            {
                var perturbedRms = ComputeRmsForProperTransform(
                    source,
                    reference,
                    result.Scale,
                    result.RotationDeg + deltaDeg,
                    result.CurrentCentroid,
                    result.ReferenceCentroid);
                perturbedRms.Should().BeGreaterThan(optimalRms - 1e-12);
            }
        }
    }

    [Fact]
    public void TryRegisterPointSets_WithLarge1e8Coordinates_ShouldEliminateCatastrophicCancellation()
    {
        const double hugeOffsetX = 1.0e8;
        const double hugeOffsetY = -1.0e8;

        var localPoints = new List<PointAlignmentPoint2D>
        {
            new(-3.25, -2.5),
            new(4.75, -1.25),
            new(5.5, 3.75),
            new(-1.5, 4.25),
            new(-4.0, 0.75)
        };

        const double expectedScale = 1.25;
        const double expectedAngleDeg = 33.75;
        var rad = expectedAngleDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        var currentLarge = localPoints
            .Select(p => new PointAlignmentPoint2D(hugeOffsetX + p.X, hugeOffsetY + p.Y))
            .ToList();

        var referenceLarge = localPoints
            .Select(p => new PointAlignmentPoint2D(
                hugeOffsetX + 12.5 + expectedScale * (cos * p.X - sin * p.Y),
                hugeOffsetY - 8.25 + expectedScale * (sin * p.X + cos * p.Y)))
            .ToList();

        var parameters = new PointAlignmentParameters(
            PointAlignmentOutputUnit.Pixel,
            "Pixel",
            PixelSize: 1.0,
            PointAlignmentTransformModel.Similarity,
            "Similarity",
            RejectCollinear: false);

        var ok = PointAlignmentCore.TryRegisterPointSets(currentLarge, referenceLarge, in parameters, out var result, out var error);

        ok.Should().BeTrue(error);
        result.Scale.Should().BeApproximately(expectedScale, 1e-8);
        result.RotationDeg.Should().BeApproximately(expectedAngleDeg, 1e-7);
        result.RmsResidual.Should().BeLessThan(1e-7);
        result.MaxResidual.Should().BeLessThan(1e-7);
    }

    [Fact]
    public void TryRegisterPointSets_TwoDistinctPoints_ShouldSucceedIn2DSo2ByDefault_AndRespectRejectCollinear()
    {
        var current = new List<PointAlignmentPoint2D>
        {
            new(10.0, 10.0),
            new(20.0, 10.0)
        };
        var reference = new List<PointAlignmentPoint2D>
        {
            new(100.0, 50.0),
            new(100.0, 70.0) // +90 deg rotation and 2x scale
        };

        var allowCollinearParams = new PointAlignmentParameters(
            PointAlignmentOutputUnit.Pixel,
            "Pixel",
            PixelSize: 1.0,
            PointAlignmentTransformModel.Similarity,
            "Similarity",
            RejectCollinear: false);

        var ok = PointAlignmentCore.TryRegisterPointSets(current, reference, in allowCollinearParams, out var result, out var error);

        ok.Should().BeTrue(error);
        result.PointCount.Should().Be(2);
        result.IsCollinear.Should().BeTrue();
        result.RotationDeg.Should().BeApproximately(90.0, 1e-10);
        result.Scale.Should().BeApproximately(2.0, 1e-10);
        result.RmsResidual.Should().BeLessThan(1e-12);

        var rejectCollinearParams = allowCollinearParams with { RejectCollinear = true };
        var rejected = PointAlignmentCore.TryRegisterPointSets(current, reference, in rejectCollinearParams, out _, out var rejectError);
        rejected.Should().BeFalse();
        rejectError.Should().Contain("Collinear");
    }

    [Fact]
    public void TryRegisterPointSets_DegenerateDuplicateOrSingularInputs_ShouldFailClosed()
    {
        var defaultParams = new PointAlignmentParameters(
            PointAlignmentOutputUnit.Pixel,
            "Pixel",
            PixelSize: 1.0,
            PointAlignmentTransformModel.Rigid,
            "Rigid",
            RejectCollinear: false);

        // 1. 点数不匹配
        PointAlignmentCore.TryRegisterPointSets(
            [new(0, 0), new(1, 0)],
            [new(0, 0), new(1, 0), new(2, 0)],
            in defaultParams,
            out _,
            out var mismatchErr).Should().BeFalse();
        mismatchErr.Should().Contain("mismatch");

        // 2. 多点路径 Count < 2
        PointAlignmentCore.TryRegisterPointSets(
            [new(0, 0)],
            [new(1, 1)],
            in defaultParams,
            out _,
            out var countErr).Should().BeFalse();
        countErr.Should().Contain("at least 2");

        // 3. 源点集坍缩为重复点（含 1e8 大坐标舍入容差内伪微扰）
        PointAlignmentCore.TryRegisterPointSets(
            [new(1e8, 1e8), new(1e8 + 1e-10, 1e8), new(1e8, 1e8 - 1e-10)],
            [new(0, 0), new(10, 0), new(0, 10)],
            in defaultParams,
            out _,
            out var collapsedSrcErr).Should().BeFalse();
        collapsedSrcErr.Should().Contain("collapsed");

        // 4. 目标点集坍缩为重复点
        PointAlignmentCore.TryRegisterPointSets(
            [new(0, 0), new(10, 0), new(0, 10)],
            [new(5, 5), new(5, 5), new(5, 5)],
            in defaultParams,
            out _,
            out var collapsedDstErr).Should().BeFalse();
        collapsedDstErr.Should().Contain("collapsed");

        // 5. 各向同性正方形镜像翻转导致 SO(2) 交叉协方差奇异坍缩（c = 0, s = 0，旋转角完全不确定）
        var square = new List<PointAlignmentPoint2D>
        {
            new(1, 1),
            new(-1, 1),
            new(-1, -1),
            new(1, -1)
        };
        var mirroredSquare = square.Select(p => new PointAlignmentPoint2D(p.X, -p.Y)).ToList();
        PointAlignmentCore.TryRegisterPointSets(
            square,
            mirroredSquare,
            in defaultParams,
            out _,
            out var singularErr).Should().BeFalse();
        singularErr.Should().Contain("singular");
    }

    [Fact]
    public void CultureInvariantParsing_UnderCommaDecimalCulture_ShouldRejectCommaNumbersBooleansAndNullDictionaryFields()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            PointAlignmentCore.TryParseFiniteDoubleInvariant("0.25", out var dotParsed).Should().BeTrue();
            dotParsed.Should().Be(0.25);

            // 严禁将德语小数逗号或英语千分位逗号悄悄解析为数值
            PointAlignmentCore.TryParseFiniteDoubleInvariant("0,25", out _).Should().BeFalse();
            PointAlignmentCore.TryParseFiniteDoubleInvariant("1,000", out _).Should().BeFalse();
            PointAlignmentCore.TryParseFiniteDoubleInvariant(true, out _).Should().BeFalse();
            PointAlignmentCore.TryParseFiniteDoubleInvariant("NaN", out _).Should().BeFalse();
            PointAlignmentCore.TryParseFiniteDoubleInvariant("Infinity", out _).Should().BeFalse();

            // 传统 Hashtable 缺失或 null 字段必须失败关闭，严禁静默回退为 0.0
            var hashtableWithNullX = new Hashtable
            {
                ["X"] = null,
                ["Y"] = 10.0
            };
            PointAlignmentCore.TryParsePoint(hashtableWithNullX, out _).Should().BeFalse();

            var validJsonPoint = JsonDocument.Parse("""{"x": "12.5", "y": -3.25}""").RootElement;
            PointAlignmentCore.TryParsePoint(validJsonPoint, out var pt).Should().BeTrue();
            pt.X.Should().Be(12.5);
            pt.Y.Should().Be(-3.25);

            var commaJsonPoint = JsonDocument.Parse("""{"x": "12,5", "y": 1.0}""").RootElement;
            PointAlignmentCore.TryParsePoint(commaJsonPoint, out _).Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(180.0, -180.0)]
    [InlineData(-180.0, -180.0)]
    [InlineData(540.0, -180.0)]
    [InlineData(270.0, -90.0)]
    [InlineData(-270.0, 90.0)]
    public void NormalizeAngleDegrees_ShouldMapToHalfOpenIntervalMinus180To180(double input, double expected)
    {
        var actual = PointAlignmentCore.NormalizeAngleDegrees(input);
        actual.Should().BeApproximately(expected, 1e-12);
        actual.Should().BeGreaterThanOrEqualTo(-180.0);
        actual.Should().BeLessThan(180.0);
        BitConverter.DoubleToInt64Bits(PointAlignmentCore.NormalizeAngleDegrees(-0.0)).Should().Be(0L);
    }

    private static List<PointAlignmentPoint2D> ApplyTransform(
        IReadOnlyList<PointAlignmentPoint2D> points,
        double scale,
        double angleDeg,
        double tx,
        double ty)
    {
        var rad = angleDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        return points
            .Select(p => new PointAlignmentPoint2D(
                scale * (cos * p.X - sin * p.Y) + tx,
                scale * (sin * p.X + cos * p.Y) + ty))
            .ToList();
    }

    private static double ComputeRmsForProperTransform(
        IReadOnlyList<PointAlignmentPoint2D> current,
        IReadOnlyList<PointAlignmentPoint2D> reference,
        double scale,
        double angleDeg,
        Position currentCentroid,
        Position referenceCentroid)
    {
        var rad = angleDeg * Math.PI / 180.0;
        var sCos = scale * Math.Cos(rad);
        var sSin = scale * Math.Sin(rad);

        double sumSq = 0.0;
        for (var i = 0; i < current.Count; i++)
        {
            var px = current[i].X - currentCentroid.X;
            var py = current[i].Y - currentCentroid.Y;
            var qx = reference[i].X - referenceCentroid.X;
            var qy = reference[i].Y - referenceCentroid.Y;

            var rx = (sCos * px - sSin * py) - qx;
            var ry = (sSin * px + sCos * py) - qy;
            sumSq += rx * rx + ry * ry;
        }

        return Math.Sqrt(sumSq / current.Count);
    }

    [Fact]
    public void TryExecute_WithNullOptionalMultiPointPorts_ShouldStillRunSinglePointAlignment()
    {
        var op = new Operator("pa_null_multi", OperatorType.PointAlignment, 0, 0);
        var inputs = new Dictionary<string, object?>
        {
            ["CurrentPoint"] = new Position(110.0, 220.0),
            ["ReferencePoint"] = new Position(100.0, 200.0),
            ["CurrentPoints"] = null,
            ["ReferencePoints"] = null
        };

        var ok = PointAlignmentCore.TryExecute(op, inputs!, out var result, out var error);

        Assert.True(ok, error);
        Assert.Equal(10.0, result.OffsetX, 6);
        Assert.Equal(20.0, result.OffsetY, 6);
    }
}
