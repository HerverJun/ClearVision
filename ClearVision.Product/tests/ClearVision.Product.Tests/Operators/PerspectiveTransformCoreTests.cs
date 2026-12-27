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

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PerspectiveTransformCoreTests
{
    [Fact]
    public void OperatorAttributes_ShouldDeclareGenerationDependenciesAndSingleRulePerParameter()
    {
        var operatorType = typeof(PerspectiveTransformOperator);

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();

        dependencies.Should().Contain(typeof(PerspectiveTransformCore));
        dependencies.Should().Contain(typeof(PerspectiveTransformImageContractProvider));
        dependencies.Should().Contain(typeof(ImageContractVariantFactory));

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();

        rules.Should().HaveCount(18);
        rules.Select(rule => rule.Parameter.ToLowerInvariant())
            .Should()
            .OnlyHaveUniqueItems();
    }

    [Fact]
    public void ParameterConstraintEvaluator_WhenJsonConfigured_ShouldDisableHideAndIgnoreLegacy16Coords()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.PerspectiveTransform)!;
        var states = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?>
            {
                ["SrcPointsJson"] = "[[0,0],[100,0],[100,100],[0,100]]",
                ["DstPointsJson"] = "[[0,0],[200,0],[200,200],[0,200]]"
            });

        var legacyNames = new[]
        {
            "SrcX1", "SrcY1", "SrcX2", "SrcY2", "SrcX3", "SrcY3", "SrcX4", "SrcY4",
            "DstX1", "DstY1", "DstX2", "DstY2", "DstX3", "DstY3", "DstX4", "DstY4"
        };

        foreach (var name in legacyNames)
        {
            var state = states.Single(item => item.Constraint.Parameter == name);
            state.EffectiveDisabled.Should().BeTrue(name);
            state.EffectiveVisible.Should().BeFalse(name);
            state.EffectiveIgnored.Should().BeTrue(name);
        }
    }

    [Fact]
    public void TryResolveSettings_ThreeTierPriority_PortsShouldOverrideJsonAndIsolateInvalidLowerTiers()
    {
        var op = CreateOperator(
            ("SrcPointsJson", "INVALID_JSON"),
            ("DstPointsJson", "INVALID_JSON"),
            ("SrcX1", "NOT_A_NUMBER"),
            ("DstY4", "NaN"),
            ("OutputWidth", 320.0),
            ("OutputHeight", "240.0"));

        var inputs = new Dictionary<string, object>
        {
            ["SrcPoints"] = new[]
            {
                new Position(0, 0),
                new Position(100, 0),
                new Position(100, 100),
                new Position(0, 100)
            },
            ["DstPoints"] = new[]
            {
                new Position(10, 20),
                new Position(210, 20),
                new Position(210, 120),
                new Position(10, 120)
            }
        };

        var ok = PerspectiveTransformCore.TryResolveSettings(op, inputs, out var settings, out var error);

        ok.Should().BeTrue(error);
        settings.SourceTier.Should().Be(PerspectivePointSourceTier.InputPorts);
        settings.PointSetMode.Should().Be("PointSetJsonOrInput");
        settings.OutputWidth.Should().Be(320);
        settings.OutputHeight.Should().Be(240);
    }

    [Fact]
    public void TryResolveSettings_WhenOnlyOneDynamicPortProvided_ShouldFailClosedEvenIfJsonIsValid()
    {
        var op = CreateOperator(
            ("SrcPointsJson", "[[0,0],[100,0],[100,100],[0,100]]"),
            ("DstPointsJson", "[[0,0],[200,0],[200,200],[0,200]]"));

        var inputs = new Dictionary<string, object>
        {
            ["SrcPoints"] = new[]
            {
                new Position(0, 0),
                new Position(100, 0),
                new Position(100, 100),
                new Position(0, 100)
            }
        };

        var ok = PerspectiveTransformCore.TryResolveSettings(op, inputs, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("成对");
    }

    [Fact]
    public void TryResolveSettings_WhenJsonTierActive_ShouldIsolateDirtyLegacy16Parameters()
    {
        var op = CreateOperator(
            ("SrcPointsJson", "[[0,0],[120,0],[120,90],[0,90]]"),
            ("DstPointsJson", "[[0,0],[240,0],[240,180],[0,180]]"),
            ("SrcX1", "BAD_LEGACY_VALUE"),
            ("SrcX2", 0.0),
            ("SrcY2", 0.0));

        var ok = PerspectiveTransformCore.TryResolveSettings(op, inputs: null, out var settings, out var error);

        ok.Should().BeTrue(error);
        settings.SourceTier.Should().Be(PerspectivePointSourceTier.JsonParameters);
        settings.PointSetMode.Should().Be("PointSetJsonOrInput");
        settings.TransformMatrix[0][0].Should().BeApproximately(2.0, 1e-9);
        settings.TransformMatrix[1][1].Should().BeApproximately(2.0, 1e-9);
    }

    [Fact]
    public void TryResolveSettings_WhenOnlyOneJsonProvided_ShouldFailClosedWithoutFallingBackToLegacy16()
    {
        var op = CreateOperator(("SrcPointsJson", "[[0,0],[100,0],[100,100],[0,100]]"));

        var ok = PerspectiveTransformCore.TryResolveSettings(op, inputs: null, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("同时提供");
    }

    [Fact]
    public void TryBuildPerspectiveMatrix_MatchingNonCyclicZOrder_ShouldSucceedWithExactTranslation()
    {
        // 源与目标同为 Z 字行优先序 [TL, TR, BL, BR]，拓扑完全一致，不得误判为自交退化
        var src = new[]
        {
            new PerspectivePoint2D(0, 0),
            new PerspectivePoint2D(180, 0),
            new PerspectivePoint2D(0, 180),
            new PerspectivePoint2D(180, 180)
        };
        var dst = new[]
        {
            new PerspectivePoint2D(10, 10),
            new PerspectivePoint2D(190, 10),
            new PerspectivePoint2D(10, 190),
            new PerspectivePoint2D(190, 190)
        };

        var ok = PerspectiveTransformCore.TryBuildPerspectiveMatrix(src, dst, out var matrix, out var error);

        ok.Should().BeTrue(error);
        matrix[0][0].Should().BeApproximately(1.0, 1e-9);
        matrix[1][1].Should().BeApproximately(1.0, 1e-9);
        matrix[0][2].Should().BeApproximately(10.0, 1e-9);
        matrix[1][2].Should().BeApproximately(10.0, 1e-9);
    }

    [Fact]
    public void TryBuildPerspectiveMatrix_BowtieSelfIntersectingCorrespondence_ShouldFailClosed()
    {
        // 源为顺时针环序 [TL, TR, BR, BL]，目标错配为 Z 字序 [TL, TR, BL, BR] 形成沙漏自交扭曲
        var src = new[]
        {
            new PerspectivePoint2D(0, 0),
            new PerspectivePoint2D(180, 0),
            new PerspectivePoint2D(180, 180),
            new PerspectivePoint2D(0, 180)
        };
        var dst = new[]
        {
            new PerspectivePoint2D(10, 10),
            new PerspectivePoint2D(190, 10),
            new PerspectivePoint2D(10, 190),
            new PerspectivePoint2D(190, 190)
        };

        var ok = PerspectiveTransformCore.TryBuildPerspectiveMatrix(src, dst, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("退化");
    }

    [Fact]
    public void TryBuildPerspectiveMatrix_ThreeCollinearPlusOneOffLine_ShouldFailClosed()
    {
        var src = new[]
        {
            new PerspectivePoint2D(0, 0),
            new PerspectivePoint2D(50, 0),
            new PerspectivePoint2D(100, 0),
            new PerspectivePoint2D(0, 100)
        };
        var dst = new[]
        {
            new PerspectivePoint2D(0, 0),
            new PerspectivePoint2D(200, 0),
            new PerspectivePoint2D(200, 200),
            new PerspectivePoint2D(0, 200)
        };

        var ok = PerspectiveTransformCore.TryBuildPerspectiveMatrix(src, dst, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("退化");
    }

    [Fact]
    public void TryBuildPerspectiveMatrix_ConcaveDartQuadrilateral_ShouldFailClosed()
    {
        // 第 3 点 (30, 30) 严格落入其余三点 (0,0)-(100,0)-(0,100) 构成的三角形内部（凹四边形）
        var src = new[]
        {
            new PerspectivePoint2D(0, 0),
            new PerspectivePoint2D(100, 0),
            new PerspectivePoint2D(25, 25),
            new PerspectivePoint2D(0, 100)
        };
        var dst = new[]
        {
            new PerspectivePoint2D(0, 0),
            new PerspectivePoint2D(200, 0),
            new PerspectivePoint2D(200, 200),
            new PerspectivePoint2D(0, 200)
        };

        var ok = PerspectiveTransformCore.TryBuildPerspectiveMatrix(src, dst, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("凹四边形");
    }

    [Fact]
    public void TryValidatePerspectiveMatrix_CrossingLineAtInfinity_ShouldFailClosed()
    {
        var src = new[]
        {
            new PerspectivePoint2D(0, 0),
            new PerspectivePoint2D(100, 0),
            new PerspectivePoint2D(100, 100),
            new PerspectivePoint2D(0, 100)
        };
        var dst = new[]
        {
            new PerspectivePoint2D(0, 0),
            new PerspectivePoint2D(-100, 0),
            new PerspectivePoint2D(-100, -100),
            new PerspectivePoint2D(0, 100)
        };

        // w = 0.02 * x - 1 => x=0 处 w=-1，x=100 处 w=+1，视平线 x=50 切穿源四边形
        var horizonCrossing = new[]
        {
            new[] { 1.0, 0.0, 0.0 },
            new[] { 0.0, 1.0, 0.0 },
            new[] { 0.02, 0.0, -1.0 }
        };

        var ok = PerspectiveTransformCore.TryValidatePerspectiveMatrix(horizonCrossing, src, dst, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("无穷远");
    }

    [Fact]
    public void TryResolveSettings_UnderTurkishCulture_ShouldUseInvariantDecimalAndRejectFractionalOutputDimension()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            var validOp = CreateOperator(
                ("SrcX2", "120.5"),
                ("SrcX3", "120.5"),
                ("SrcY3", "80.25"),
                ("SrcY4", "80.25"),
                ("OutputWidth", JsonDocument.Parse("640.0").RootElement.Clone()),
                ("OutputHeight", 480));

            PerspectiveTransformCore.TryResolveSettings(validOp, inputs: null, out var settings, out var error)
                .Should().BeTrue(error);
            settings.SrcPoints[1].X.Should().BeApproximately(120.5, 1e-9);

            var fractionalDimOp = CreateOperator(("OutputWidth", 640.5));
            PerspectiveTransformCore.TryResolveSettings(fractionalDimOp, inputs: null, out _, out _)
                .Should().BeFalse();

            var commaDecimalOp = CreateOperator(("SrcX2", "120,5"));
            PerspectiveTransformCore.TryResolveSettings(commaDecimalOp, inputs: null, out _, out _)
                .Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ValidateParameters_ShouldDeferPortOverridablePointGeometry_WhileRejectingInvalidOutputDimensions()
    {
        // 当流程通过 SrcPoints/DstPoints 端口输入点集时，静态旧版坐标可能保留重合零值或历史残余 JSON；
        // ValidateParameters（无连接上下文，供 ValidateFlow 与 RuntimePackageExporter 调用）不得误拒该节点。
        var coincidentLegacyOp = CreateOperator(
            ("SrcX1", 0.0), ("SrcY1", 0.0),
            ("SrcX2", 0.0), ("SrcY2", 0.0),
            ("SrcX3", 0.0), ("SrcY3", 0.0),
            ("SrcX4", 0.0), ("SrcY4", 0.0),
            ("OutputWidth", 640),
            ("OutputHeight", 480));

        PerspectiveTransformCore.ValidateParameters(coincidentLegacyOp).IsValid.Should().BeTrue();

        // 若执行期确实未连入端口，TryResolveSettings 仍严格失败关闭拦截退化四边形
        PerspectiveTransformCore.TryResolveSettings(coincidentLegacyOp, inputs: null, out _, out var noPortError)
            .Should().BeFalse();
        noPortError.Should().NotBeNullOrWhiteSpace();

        // 若执行期连入合法 SrcPoints/DstPoints 端口，则完全忽略重合旧版坐标并成功求解
        var portInputs = new Dictionary<string, object>
        {
            ["SrcPoints"] = new[]
            {
                new Position(0, 0),
                new Position(120, 0),
                new Position(120, 90),
                new Position(0, 90)
            },
            ["DstPoints"] = new[]
            {
                new Position(0, 0),
                new Position(240, 0),
                new Position(240, 180),
                new Position(0, 180)
            }
        };
        PerspectiveTransformCore.TryResolveSettings(coincidentLegacyOp, portInputs, out var resolved, out var portError)
            .Should().BeTrue(portError);
        resolved.SourceTier.Should().Be(PerspectivePointSourceTier.InputPorts);

        // 无条件生效的 OutputWidth / OutputHeight 非法值必须在 ValidateParameters 阶段直接拦截
        foreach (var badDim in new object[] { 0, -10, 8193, 640.5, "NaN", true })
        {
            PerspectiveTransformCore.ValidateParameters(CreateOperator(("OutputWidth", badDim))).IsValid
                .Should().BeFalse($"OutputWidth={badDim} must fail ValidateParameters");
            PerspectiveTransformCore.ValidateParameters(CreateOperator(("OutputHeight", badDim))).IsValid
                .Should().BeFalse($"OutputHeight={badDim} must fail ValidateParameters");
        }
    }

    [Fact]
    public void TryResolveSettings_LargeCoordinateTranslationAndScale_ShouldNotFalseRejectHomographyAndRejectDuplicates()
    {
        // 大坐标平移 + 缩放单应矩阵：旧版 ||H||_F^3 混合量纲容易误判奇异，Hartley 归一化后必须稳定放行
        var largeInputs = new Dictionary<string, object>
        {
            ["SrcPoints"] = new[]
            {
                new Position(2000, 1500),
                new Position(6000, 1500),
                new Position(6000, 4500),
                new Position(2000, 4500)
            },
            ["DstPoints"] = new[]
            {
                new Position(0, 0),
                new Position(400, 0),
                new Position(400, 300),
                new Position(0, 300)
            }
        };
        var op = CreateOperator(("OutputWidth", 400), ("OutputHeight", 300));
        PerspectiveTransformCore.TryResolveSettings(op, largeInputs, out var settings, out var err)
            .Should().BeTrue(err);
        settings.TransformMatrix.Should().HaveCount(3);

        // 重复参数大小写冲突拦截
        var dupParamOp = CreateOperator(("OutputWidth", 400), ("outputwidth", 500));
        PerspectiveTransformCore.ValidateParameters(dupParamOp).IsValid.Should().BeFalse();

        // 输入端口大小写冲突拦截
        var dupPortInputs = new Dictionary<string, object>
        {
            ["SrcPoints"] = largeInputs["SrcPoints"],
            ["srcpoints"] = largeInputs["SrcPoints"],
            ["DstPoints"] = largeInputs["DstPoints"]
        };
        PerspectiveTransformCore.TryResolveSettings(op, dupPortInputs, out _, out var portErr)
            .Should().BeFalse();
        portErr.Should().Contain("冲突");
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("perspective", OperatorType.PerspectiveTransform, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value));
        }

        return op;
    }
}
