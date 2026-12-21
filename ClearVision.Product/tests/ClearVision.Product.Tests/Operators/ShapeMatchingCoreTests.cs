using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class ShapeMatchingCoreTests
{
    private static Operator CreateOp(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("ShapeCore", OperatorType.ShapeMatching, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    [Fact]
    public void TryResolveParameters_Defaults_ShouldSucceedWithCanonicalValues()
    {
        var ok = ShapeMatchingCore.TryResolveParameters(CreateOp(), out var p, out var error);

        ok.Should().BeTrue(error);
        p.MatchMode.Should().Be(ShapeMatchingMode.GrayTemplate);
        p.CanonicalMatchMode.Should().Be("GrayTemplate");
        p.OriginMode.Should().Be(ShapeMatchingOriginMode.Center);
        p.CanonicalOriginMode.Should().Be("Center");
        p.MinScore.Should().Be(0.7);
        p.MaxMatches.Should().Be(1);
        p.AngleStart.Should().Be(-30.0);
        p.AngleExtent.Should().Be(60.0);
        p.AngleStep.Should().Be(1.0);
        p.ScaleMin.Should().Be(1.0);
        p.ScaleMax.Should().Be(1.0);
        p.ScaleStep.Should().Be(0.1);
        p.NumLevels.Should().Be(3);
        p.IgnorePolarity.Should().BeFalse();
        p.MaxModelPoints.Should().Be(260);
    }

    [Theory]
    [InlineData("graytemplate", "GrayTemplate")]
    [InlineData("SPARSEGRADIENT", "SparseGradient")]
    public void TryResolveParameters_MatchModeCaseInsensitive_ShouldNormalize(string raw, string canonical)
    {
        var op = CreateOp(("MatchMode", raw));
        ShapeMatchingCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.CanonicalMatchMode.Should().Be(canonical);
        p.IsSparseGradient.Should().Be(canonical == "SparseGradient");
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("")]
    [InlineData(123)]
    public void TryResolveParameters_InvalidMatchMode_ShouldFail(object raw)
    {
        var op = CreateOp(("MatchMode", raw));
        ShapeMatchingCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("MatchMode");
    }

    [Theory]
    [InlineData("center", "Center")]
    [InlineData("TOPLEFT", "TopLeft")]
    [InlineData("custom", "Custom")]
    public void TryResolveParameters_OriginModeCaseInsensitive_ShouldNormalize(string raw, string expectedCanonical)
    {
        var op = CreateOp(("OriginMode", raw));
        ShapeMatchingCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.CanonicalOriginMode.Should().Be(expectedCanonical);
    }

    [Fact]
    public void TryResolveParameters_InvalidOriginMode_ShouldFail()
    {
        var op = CreateOp(("OriginMode", "BottomRight"));
        ShapeMatchingCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("OriginMode");
    }

    [Theory]
    [InlineData("MinScore", 0.05)]
    [InlineData("MinScore", 1.05)]
    [InlineData("MinScore", "NaN")]
    [InlineData("MinScore", "Infinity")]
    [InlineData("MinScore", true)]
    [InlineData("MaxMatches", 0)]
    [InlineData("MaxMatches", 51)]
    [InlineData("MaxMatches", "1,000")]
    [InlineData("AngleStart", -181.0)]
    [InlineData("AngleStart", 181.0)]
    [InlineData("AngleExtent", -0.1)]
    [InlineData("AngleExtent", 361.0)]
    [InlineData("AngleStep", 0.05)]
    [InlineData("AngleStep", 10.5)]
    [InlineData("ScaleMin", 0.1)]
    [InlineData("ScaleMax", 3.5)]
    [InlineData("ScaleStep", 0.005)]
    [InlineData("ScaleStep", 1.5)]
    [InlineData("NumLevels", 0)]
    [InlineData("NumLevels", 7)]
    public void TryResolveParameters_OutOfRangeOrMalformedNumeric_ShouldFail(string name, object value)
    {
        var op = CreateOp((name, value));
        ShapeMatchingCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain(name);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void TryReadStrictDoubleValue_NonFiniteDoubles_ShouldFail(double raw)
    {
        ShapeMatchingCore.TryReadStrictDoubleValue(raw, 0.5, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ScaleMinGreaterThanScaleMax_ShouldFail()
    {
        var op = CreateOp(("ScaleMin", 1.5), ("ScaleMax", 1.0));
        ShapeMatchingCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("ScaleMin");
    }

    [Fact]
    public void TryResolveParameters_JsonElementValues_ShouldBeAccepted()
    {
        using var doc = JsonDocument.Parse("""
            {"minScore":0.85,"maxMatches":5,"angleStep":"2.5","ignorePolarity":true,"maxModelPoints":400}
            """);
        var root = doc.RootElement;
        var op = CreateOp(
            ("MatchMode", "SparseGradient"),
            ("MinScore", root.GetProperty("minScore")),
            ("MaxMatches", root.GetProperty("maxMatches")),
            ("AngleStep", root.GetProperty("angleStep")),
            ("IgnorePolarity", root.GetProperty("ignorePolarity")),
            ("MaxModelPoints", root.GetProperty("maxModelPoints")));

        ShapeMatchingCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.MinScore.Should().Be(0.85);
        p.MaxMatches.Should().Be(5);
        p.AngleStep.Should().Be(2.5);
        p.IgnorePolarity.Should().BeTrue();
        p.MaxModelPoints.Should().Be(400);
    }

    [Fact]
    public void TryResolveParameters_GrayTemplate_ShouldPhysicallyIsolateSparseGradientDirtyValues()
    {
        var op = CreateOp(
            ("MatchMode", "GrayTemplate"),
            ("IgnorePolarity", "not-a-bool"),
            ("MaxModelPoints", 999999));

        ShapeMatchingCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.IgnorePolarity.Should().BeFalse();
        p.MaxModelPoints.Should().Be(ShapeMatchingCore.DefaultMaxModelPoints);
    }

    [Theory]
    [InlineData("not-a-bool", 260)]
    [InlineData(true, 10)]
    [InlineData(false, 2500)]
    public void TryResolveParameters_SparseGradient_ShouldStrictlyValidateSparseOnlyParams(object ignorePolarity, int maxModelPoints)
    {
        var op = CreateOp(
            ("MatchMode", "SparseGradient"),
            ("IgnorePolarity", ignorePolarity),
            ("MaxModelPoints", maxModelPoints));

        ShapeMatchingCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_NonCustomOrigin_ShouldPhysicallyIsolateOriginXYDirtyValues()
    {
        var op = CreateOp(
            ("OriginMode", "Center"),
            ("OriginX", "NaN"),
            ("OriginY", "invalid"));

        ShapeMatchingCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.OriginX.Should().Be(0.0);
        p.OriginY.Should().Be(0.0);
    }

    [Theory]
    [InlineData("NaN", 0.0)]
    [InlineData(0.0, "Infinity")]
    [InlineData("bad", 5.0)]
    public void TryResolveParameters_CustomOrigin_ShouldRejectNonFiniteOrMalformedOriginXY(object ox, object oy)
    {
        var op = CreateOp(("OriginMode", "Custom"), ("OriginX", ox), ("OriginY", oy));
        ShapeMatchingCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_EmptyTemplatePath_ShouldPassStaticValidation()
    {
        var op = CreateOp(("TemplatePath", ""));
        ShapeMatchingCore.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void TryResolveTemplateSource_ShouldEnforcePortOrPathAtRuntime()
    {
        ShapeMatchingCore.TryResolveTemplateSource(hasTemplatePort: true, templatePath: "", out var usePort, out _).Should().BeTrue();
        usePort.Should().BeTrue();

        ShapeMatchingCore.TryResolveTemplateSource(hasTemplatePort: false, templatePath: "/tmp/t.png", out usePort, out _).Should().BeTrue();
        usePort.Should().BeFalse();

        ShapeMatchingCore.TryResolveTemplateSource(hasTemplatePort: false, templatePath: "   ", out _, out var error).Should().BeFalse();
        error.Should().Contain("Template");
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldCanonicalizeAndRejectUnknownOrDuplicates()
    {
        var raw = new Dictionary<string, object> { ["image"] = "img", ["TEMPLATE"] = "tmpl" };
        ShapeMatchingCore.TryNormalizeInputPorts(raw, out var norm, out var error).Should().BeTrue(error);
        norm!.Keys.Should().BeEquivalentTo(["Image", "Template"]);

        var dup = new Dictionary<string, object> { ["Image"] = "a", ["image"] = "b" };
        ShapeMatchingCore.TryNormalizeInputPorts(dup, out _, out error).Should().BeFalse();
        error.Should().Contain("Duplicate");

        var flowInjected = new Dictionary<string, object>
        {
            ["image"] = "a",
            ["MinScore"] = 0.75,
            ["MatchMode"] = "SparseGradient",
            ["__spatial_context"] = "ctx"
        };
        ShapeMatchingCore.TryNormalizeInputPorts(flowInjected, out var normFlow, out error).Should().BeTrue(error);
        normFlow.Should().ContainKeys("Image", "MinScore", "MatchMode", "__spatial_context");
        normFlow.Should().NotContainKey("image");

        ShapeMatchingCore.TryNormalizeInputPorts(null, out var nullNorm, out _).Should().BeTrue();
        nullNorm.Should().BeNull();
    }

    [Fact]
    public void ResolveEffectiveTopLevel_ShouldSkipLevelsWithFewerThan12Points()
    {
        ShapeMatchingCore.ResolveEffectiveTopLevel([120, 45, 11, 4]).Should().Be(1);
        ShapeMatchingCore.ResolveEffectiveTopLevel([8, 3, 1]).Should().Be(0);
        ShapeMatchingCore.ResolveEffectiveTopLevel([200, 100, 40, 12]).Should().Be(3);
        ShapeMatchingCore.ResolveEffectiveTopLevel([]).Should().Be(0);
    }

    [Fact]
    public void ComputeExactRotationCenter_OddTemplate_ShouldPreserveHalfPixelPrecisionAndZeroIdentityShift()
    {
        var center = ShapeMatchingCore.ComputeExactRotationCenter(49, 47);
        center.X.Should().Be(24.5);
        center.Y.Should().Be(23.5);

        var geomCenter = ShapeMatchingCore.ComputeTransformGeometry(49, 47, 0.0, 1.0, center);
        geomCenter.CenterOffset.X.Should().BeApproximately(24.5, 1e-9);
        geomCenter.CenterOffset.Y.Should().BeApproximately(23.5, 1e-9);
        geomCenter.ReferenceOffset.X.Should().BeApproximately(24.5, 1e-9);
        geomCenter.ReferenceOffset.Y.Should().BeApproximately(23.5, 1e-9);

        var geomTopLeft = ShapeMatchingCore.ComputeTransformGeometry(49, 47, 0.0, 1.0, new ShapeMatchingPoint2D(0.0, 0.0));
        geomTopLeft.ReferenceOffset.X.Should().BeApproximately(0.0, 1e-9);
        geomTopLeft.ReferenceOffset.Y.Should().BeApproximately(0.0, 1e-9);
    }

    [Fact]
    public void BuildRefinedAnglesAndScales_NearBounds_ShouldRetainCandidatePose()
    {
        var angles = ShapeMatchingCore.BuildRefinedAngles([(17.3, 0.9)], -20.0, 20.0, 2.0);
        angles.Should().Contain(17.3);
        angles.Should().AllSatisfy(a => a.Should().BeInRange(-20.0, 20.0));

        var scales = ShapeMatchingCore.BuildRefinedScales([(1.93, 0.9)], 1.0, 2.0, 0.1);
        scales.Should().Contain(1.93);
        scales.Should().AllSatisfy(s => s.Should().BeInRange(1.0, 2.0));
    }

    [Fact]
    public void SelectNonMaxSuppressedIndices_ShouldSuppressOverlapAndBreakTiesDeterministically()
    {
        var boxes = new[]
        {
            new ShapeMatchingBox(10, 10, 40, 40, 0.0, 1.0, 0.9),
            new ShapeMatchingBox(12, 12, 40, 40, 0.0, 1.0, 0.85),
            new ShapeMatchingBox(100, 100, 40, 40, 0.0, 1.0, 0.9)
        };

        var kept = ShapeMatchingCore.SelectNonMaxSuppressedIndices(boxes, 0.5f);
        kept.Should().Equal([0, 2]);
        ShapeMatchingCore.CalculateIoU(boxes[0], boxes[2]).Should().Be(0f);
        ShapeMatchingCore.CalculateIoU(boxes[0], boxes[1]).Should().BeGreaterThan(0.5f);
    }

    [Fact]
    public void TryComputeSafeSubCanvasRect_LargeCanvas_ShouldClampToBounds()
    {
        ShapeMatchingCore.TryComputeSafeSubCanvasRect(32768, 32768, 32700, 32700, 100, 100, 32,
            out var x, out var y, out var w, out var h).Should().BeTrue();
        x.Should().Be(32668);
        y.Should().Be(32668);
        (x + w).Should().Be(32768);
        (y + h).Should().Be(32768);
    }

    [Fact]
    public void NormalizeAngleDifferenceDeg_ShouldWrapAcross360()
    {
        ShapeMatchingCore.NormalizeAngleDifferenceDeg(355.0, 5.0).Should().BeApproximately(10.0, 1e-9);
        ShapeMatchingCore.NormalizeAngleDifferenceDeg(-179.0, 179.0).Should().BeApproximately(2.0, 1e-9);
    }

    [Fact]
    public void ImageContractProvider_DualPorts28Variants_ShouldHaveZeroUnknownAndNoMinMax()
    {
        var provider = new ShapeMatchingImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.ShapeMatching, ["Image", "Template"], OperatorLifecycle.Stable);

        contracts.Should().HaveCount(2);
        foreach (var contract in contracts)
        {
            contract.Variants.Should().HaveCount(28);
            contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(9);
            contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(19);
            contract.Variants.Count(v => v.Admission == ImageContractAdmission.Unknown).Should().Be(0);

            foreach (var v32 in contract.Variants.Where(v => v.Depth == "CV_32F" && v.Admission == ImageContractAdmission.Allowed))
            {
                v32.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
            }

            contract.InputDepthPolicy.Should().NotContain("MinMax");
            contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
            contract.OutputDepthPolicy.Should().NotContain("MinMax");
            contract.DynamicRangePolicy.Should().NotContain("MinMax");
            contract.Variants.Should().AllSatisfy(v =>
            {
                v.Condition.Should().NotContain("MinMax");
                v.ConversionPolicy.Should().NotContain("MinMax");
                v.OutputDepthPolicy.Should().NotContain("MinMax");
                v.DynamicRangePolicy.Should().NotContain("MinMax");
            });
        }
    }

    [Fact]
    public void ParameterRules_ShouldFollowSingleRulePerParameterCnfAndTemplateOptionalContract()
    {
        var rules = typeof(ShapeMatchingOperator).GetCustomAttributes<OperatorParameterRuleAttribute>().ToList();
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().AllSatisfy(g => g.Count().Should().BeLessOrEqualTo(1));

        var templateRule = rules.Single(r => r.Parameter == "TemplatePath");
        templateRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        templateRule.ResourceKind.Should().Be(OperatorResourceKind.TemplateResource);
        templateRule.SatisfiedByInputPorts.Should().Equal(["Template"]);

        var templateParam = typeof(ShapeMatchingOperator).GetCustomAttributes<OperatorParamAttribute>()
            .Single(p => p.Name == "TemplatePath");
        templateParam.IsRequired.Should().BeFalse();

        rules.Single(r => r.Parameter == "OriginX").IgnoredWhenAll.Should().Equal(["OriginMode!=Custom"]);
        rules.Single(r => r.Parameter == "OriginY").IgnoredWhenAll.Should().Equal(["OriginMode!=Custom"]);
        rules.Single(r => r.Parameter == "IgnorePolarity").IgnoredWhenAll.Should().Equal(["MatchMode!=SparseGradient"]);
        rules.Single(r => r.Parameter == "MaxModelPoints").IgnoredWhenAll.Should().Equal(["MatchMode!=SparseGradient"]);
    }

    [Fact]
    public void ArchitectureReflectionGuards_ShouldPreserveDisplayNameDisposableCacheAndDependencies()
    {
        var meta = typeof(ShapeMatchingOperator).GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("旋转尺度模板匹配");

        typeof(IDisposable).IsAssignableFrom(typeof(ShapeMatchingOperator)).Should().BeTrue();
        typeof(ShapeMatchingOperator)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Any(f => f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(RefCountedResourceCache<,>))
            .Should().BeTrue();

        var contractProviderAttr = typeof(ShapeMatchingOperator).GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractProviderAttr.Should().NotBeNull();
        contractProviderAttr!.ProviderType.Should().Be(typeof(ShapeMatchingImageContractProvider));

        var deps = typeof(ShapeMatchingOperator).GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToList();
        deps.Select(d => d.DependencyType).Should().Contain(
        [
            typeof(ShapeMatchingCore),
            typeof(ShapeMatchingImageContractProvider),
            typeof(SparseGradientShapeEngine),
            typeof(ImageContractVariantFactory),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(OperatorImageDepthHelper)
        ]);
    }
}
