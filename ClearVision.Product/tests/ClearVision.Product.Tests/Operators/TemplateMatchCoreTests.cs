// TemplateMatchCoreTests.cs
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class TemplateMatchCoreTests
{
    private static Operator CreateOp(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("tm_core_test", OperatorType.TemplateMatching, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value));
        }

        return op;
    }

    [Fact]
    public void TryResolveParameters_Defaults_ShouldSucceedWithCanonicalValues()
    {
        var op = CreateOp();
        var ok = TemplateMatchCore.TryResolveParameters(op, out var p, out var error);

        ok.Should().BeTrue(error);
        p.Method.Should().Be(TemplateMatchMethodKind.CCoeffNormed);
        p.CanonicalMethodName.Should().Be("CCoeffNormed");
        p.Domain.Should().Be(TemplateMatchDomainKind.Gray);
        p.CanonicalDomainName.Should().Be("Gray");
        p.Threshold.Should().Be(0.8);
        p.MaxMatches.Should().Be(1);
        p.UseRoi.Should().BeFalse();
        p.OriginMode.Should().Be(TemplateMatchOriginModeKind.Center);
        p.PoseSearch.Enabled.Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_CaseInsensitiveAndJsonElement_ShouldParseStrictly()
    {
        using var doc = JsonDocument.Parse("{\"threshold\":0.65,\"maxMatches\":5,\"useRoi\":true}");
        var root = doc.RootElement;
        var op = CreateOp(
            ("threshold", root.GetProperty("threshold").Clone()),
            ("MaxMatches", root.GetProperty("maxMatches").Clone()),
            ("UseRoi", root.GetProperty("useRoi").Clone()),
            ("RoiX", 10),
            ("RoiY", 20),
            ("RoiWidth", 100),
            ("RoiHeight", 80),
            ("Method", "NCC"),
            ("Domain", "NGVC"),
            ("OriginMode", "Custom"),
            ("OriginX", "12.5"),
            ("OriginY", "-3.25"));

        var ok = TemplateMatchCore.TryResolveParameters(op, out var p, out var error);
        ok.Should().BeTrue(error);
        p.Threshold.Should().BeApproximately(0.65, 1e-12);
        p.MaxMatches.Should().Be(5);
        p.CanonicalMethodName.Should().Be("CCoeffNormed");
        p.CanonicalDomainName.Should().Be("GradientVector");
        p.OriginMode.Should().Be(TemplateMatchOriginModeKind.Custom);
        p.OriginX.Should().BeApproximately(12.5, 1e-12);
        p.OriginY.Should().BeApproximately(-3.25, 1e-12);
        p.RoiX.Should().Be(10);
        p.RoiY.Should().Be(20);
        p.RoiWidth.Should().Be(100);
        p.RoiHeight.Should().Be(80);
    }

    [Theory]
    [InlineData("UnknownMethod")]
    [InlineData("")]
    [InlineData("TM_CCOEFF_NORMED")]
    public void TryResolveParameters_UnknownMethod_ShouldFailClosed(string method)
    {
        var op = CreateOp(("Method", method));
        TemplateMatchCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("UnknownDomain")]
    [InlineData("Color")]
    [InlineData("")]
    public void TryResolveParameters_UnknownDomain_ShouldFailClosed(string domain)
    {
        var op = CreateOp(("Domain", domain));
        TemplateMatchCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("BottomRight")]
    [InlineData("")]
    public void TryResolveParameters_UnknownOriginMode_ShouldFailClosed(string originMode)
    {
        var op = CreateOp(("OriginMode", originMode));
        TemplateMatchCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryResolveParameters_DuplicateParameterNames_ShouldFail()
    {
        var op = CreateOp(("Threshold", 0.7), ("threshold", 0.8));
        TemplateMatchCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("Duplicate");
    }

    [Theory]
    [InlineData(true)]
    [InlineData("1,0")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void TryResolveParameters_InvalidThreshold_ShouldReject(object badValue)
    {
        var op = CreateOp(("Threshold", badValue));
        TemplateMatchCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryResolveParameters_DoubleNaNAndInfinity_ShouldReject()
    {
        TemplateMatchCore.TryResolveParameters(CreateOp(("Threshold", "NaN")), out _, out _).Should().BeFalse();
        TemplateMatchCore.TryResolveParameters(CreateOp(("Threshold", "Infinity")), out _, out _).Should().BeFalse();
        TemplateMatchCore.TryResolveParameters(CreateOp(("Threshold", "-Infinity")), out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(1.5)]
    [InlineData(true)]
    [InlineData("1,000")]
    public void TryResolveParameters_InvalidMaxMatches_ShouldReject(object badValue)
    {
        var op = CreateOp(("MaxMatches", badValue));
        TemplateMatchCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_InactiveRoiOriginAndPose_ShouldPhysicallyIsolateDirtyValues()
    {
        var op = CreateOp(
            ("UseRoi", false),
            ("RoiX", "bad_int"),
            ("RoiY", -999),
            ("RoiWidth", -5),
            ("RoiHeight", "NaN"),
            ("OriginMode", "Center"),
            ("OriginX", "NaN"),
            ("OriginY", "not_a_number"),
            ("EnablePoseSearch", false),
            ("AngleStart", 9999.0),
            ("AngleExtent", -100.0),
            ("AngleStep", 0.0),
            ("ScaleMin", 5.0),
            ("ScaleMax", 0.1),
            ("ScaleStep", -1.0),
            ("PyramidLevels", 99));

        var ok = TemplateMatchCore.TryResolveParameters(op, out var p, out var error);
        ok.Should().BeTrue(error);
        p.RoiX.Should().Be(0);
        p.RoiY.Should().Be(0);
        p.RoiWidth.Should().Be(0);
        p.RoiHeight.Should().Be(0);
        p.OriginX.Should().Be(0.0);
        p.OriginY.Should().Be(0.0);
        p.PoseSearch.Enabled.Should().BeFalse();
        p.PoseSearch.PyramidLevels.Should().Be(1);
    }

    [Fact]
    public void TryResolveParameters_ActiveRoi_ShouldValidateDimensions()
    {
        var op = CreateOp(("UseRoi", true), ("RoiX", 0), ("RoiY", 0), ("RoiWidth", 0), ("RoiHeight", 50));
        TemplateMatchCore.TryResolveParameters(op, out _, out _).Should().BeFalse();

        var opNeg = CreateOp(("UseRoi", true), ("RoiX", -1), ("RoiY", 0), ("RoiWidth", 50), ("RoiHeight", 50));
        TemplateMatchCore.TryResolveParameters(opNeg, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ActiveCustomOrigin_ShouldRejectNonFinite()
    {
        var op = CreateOp(("OriginMode", "Custom"), ("OriginX", "NaN"), ("OriginY", 0.0));
        TemplateMatchCore.TryResolveParameters(op, out _, out _).Should().BeFalse();

        var opInf = CreateOp(("OriginMode", "Custom"), ("OriginX", "Infinity"), ("OriginY", 0.0));
        TemplateMatchCore.TryResolveParameters(opInf, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ActivePoseSearch_ShouldValidateBounds()
    {
        var valid = CreateOp(
            ("EnablePoseSearch", true),
            ("AngleStart", -180.0),
            ("AngleExtent", 360.0),
            ("AngleStep", 0.1),
            ("ScaleMin", 0.2),
            ("ScaleMax", 3.0),
            ("ScaleStep", 0.01),
            ("PyramidLevels", 4));
        TemplateMatchCore.TryResolveParameters(valid, out _, out var err).Should().BeTrue(err);

        var badScaleOrder = CreateOp(("EnablePoseSearch", true), ("ScaleMin", 1.5), ("ScaleMax", 1.0));
        TemplateMatchCore.TryResolveParameters(badScaleOrder, out _, out _).Should().BeFalse();

        var badAngleStep = CreateOp(("EnablePoseSearch", true), ("AngleStep", 0.0));
        TemplateMatchCore.TryResolveParameters(badAngleStep, out _, out _).Should().BeFalse();

        var badPyramid = CreateOp(("EnablePoseSearch", true), ("PyramidLevels", 5));
        TemplateMatchCore.TryResolveParameters(badPyramid, out _, out _).Should().BeFalse();

        var badAngleStart = CreateOp(("EnablePoseSearch", true), ("AngleStart", 181.0));
        TemplateMatchCore.TryResolveParameters(badAngleStart, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void ParameterRules_ShouldBeSingleConditionCnfAndAtMostOnePerParameter()
    {
        var rules = typeof(TemplateMatchOperator)
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToList();

        rules.Should().NotBeEmpty();
        var byParam = rules.GroupBy(static r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        foreach (var group in byParam)
        {
            group.Should().HaveCount(1, $"Parameter '{group.Key}' must have at most 1 OperatorParameterRule attribute.");
            var rule = group.Single();
            (rule.DisabledWhenAll?.Length ?? 0).Should().BeLessThanOrEqualTo(1);
            (rule.HiddenWhenAll?.Length ?? 0).Should().BeLessThanOrEqualTo(1);
            (rule.IgnoredWhenAll?.Length ?? 0).Should().BeLessThanOrEqualTo(1);
            (rule.RequiredWhenAll?.Length ?? 0).Should().Be(0);
        }

        foreach (var roiParam in new[] { "RoiX", "RoiY", "RoiWidth", "RoiHeight" })
        {
            var r = rules.Single(x => x.Parameter == roiParam);
            r.DisabledWhenAll.Should().Equal("UseRoi!=true");
            r.HiddenWhenAll.Should().Equal("UseRoi!=true");
        }

        foreach (var originParam in new[] { "OriginX", "OriginY" })
        {
            var r = rules.Single(x => x.Parameter == originParam);
            r.DisabledWhenAll.Should().Equal("OriginMode!=Custom");
            r.HiddenWhenAll.Should().Equal("OriginMode!=Custom");
        }

        foreach (var poseParam in new[] { "AngleStart", "AngleExtent", "AngleStep", "ScaleMin", "ScaleMax", "ScaleStep", "PyramidLevels" })
        {
            var r = rules.Single(x => x.Parameter == poseParam);
            r.DisabledWhenAll.Should().Equal("EnablePoseSearch!=true");
            r.HiddenWhenAll.Should().Equal("EnablePoseSearch!=true");
        }
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseRejectUnknownAndAmbiguous()
    {
        TemplateMatchCore.TryNormalizeInputPorts(null, out _, out _).Should().BeFalse();

        var inputs = new Dictionary<string, object>
        {
            ["image"] = new object(),
            ["TEMPLATE"] = new object(),
            ["mAsK"] = new object()
        };
        TemplateMatchCore.TryNormalizeInputPorts(inputs, out var hasMask, out var err).Should().BeTrue(err);
        hasMask.Should().BeTrue();
        inputs.Keys.Should().BeEquivalentTo(["Image", "Template", "Mask"]);

        var flowInjected = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["image"] = new object(),
            ["template"] = new object(),
            ["Threshold"] = 0.85,
            ["Method"] = "CCoeffNormed",
            ["__spatial_context"] = "ctx"
        };
        TemplateMatchCore.TryNormalizeInputPorts(flowInjected, out var flowHasMask, out err).Should().BeTrue(err);
        flowHasMask.Should().BeFalse();
        flowInjected.Should().ContainKeys("Image", "Template", "Threshold", "Method", "__spatial_context");

        var dup = new Dictionary<string, object> { ["Image"] = new object(), ["image"] = new object() };
        TemplateMatchCore.TryNormalizeInputPorts(dup, out _, out err).Should().BeFalse();
        err.Should().Contain("Ambiguous");
    }

    [Theory]
    [InlineData(TemplateMatchMethodKind.SqDiff, true)]
    [InlineData(TemplateMatchMethodKind.CCorrNormed, true)]
    [InlineData(TemplateMatchMethodKind.CCoeffNormed, false)]
    [InlineData(TemplateMatchMethodKind.SqDiffNormed, false)]
    [InlineData(TemplateMatchMethodKind.CCorr, false)]
    [InlineData(TemplateMatchMethodKind.CCoeff, false)]
    public void IsOpenCvMaskedTemplateMethodSupported_ShouldMatchNativeMatrix(TemplateMatchMethodKind method, bool expected)
    {
        var supported = TemplateMatchCore.IsOpenCvMaskedTemplateMethodSupported(method, out var error);
        supported.Should().Be(expected);
        if (!expected)
        {
            error.Should().Contain(TemplateMatchCore.FailureCodeMaskMethodUnsupported);
        }
    }

    [Fact]
    public void TryResolveSearchRoi_ShouldClipOrRejectDisjoint()
    {
        TemplateMatchCore.TryResolveSearchRoi(false, 0, 0, 0, 0, 200, 150, out var full, out var err).Should().BeTrue(err);
        full.Should().Be(new TemplateMatchRect(0, 0, 200, 150));

        TemplateMatchCore.TryResolveSearchRoi(true, 180, 130, 50, 50, 200, 150, out var clipped, out err).Should().BeTrue(err);
        clipped.Should().Be(new TemplateMatchRect(180, 130, 20, 20));

        TemplateMatchCore.TryResolveSearchRoi(true, 300, 300, 20, 20, 200, 150, out _, out _).Should().BeFalse();
        TemplateMatchCore.TryResolveSearchRoi(false, 0, 0, 0, 0, 0, 100, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void EstimateSubpixelPeak3x3_IdealShiftedQuadratic_ShouldRecoverOffset()
    {
        const double trueX = 0.23;
        const double trueY = -0.17;
        double F(double x, double y) => 1.0 - (0.8 * (x - trueX) * (x - trueX)) - (0.6 * (y - trueY) * (y - trueY)) - (0.1 * (x - trueX) * (y - trueY));

        var peak = TemplateMatchCore.EstimateSubpixelPeak3x3(
            F(-1, -1), F(0, -1), F(1, -1),
            F(-1, 0),  F(0, 0),  F(1, 0),
            F(-1, 1),  F(0, 1),  F(1, 1));

        peak.IsDegenerate.Should().BeFalse();
        peak.OffsetX.Should().BeApproximately(trueX, 1e-6);
        peak.OffsetY.Should().BeApproximately(trueY, 1e-6);
        peak.Curvature.Should().BeGreaterThan(0.0);
    }

    [Fact]
    public void EstimateSubpixelPeak3x3_DegenerateSaddleAndNonFinite_ShouldFallbackToZero()
    {
        var flat = TemplateMatchCore.EstimateSubpixelPeak3x3(1, 1, 1, 1, 1, 1, 1, 1, 1);
        flat.IsDegenerate.Should().BeTrue();
        flat.OffsetX.Should().Be(0.0);
        flat.OffsetY.Should().Be(0.0);

        // Saddle surface f(x,y) = -x^2 + y^2
        var saddle = TemplateMatchCore.EstimateSubpixelPeak3x3(0, 1, 0, -1, 0, -1, 0, 1, 0);
        saddle.IsDegenerate.Should().BeTrue();
        saddle.OffsetX.Should().Be(0.0);
        saddle.OffsetY.Should().Be(0.0);

        var nan = TemplateMatchCore.EstimateSubpixelPeak3x3(double.NaN, 0, 0, 0, 1, 0, 0, 0, 0);
        nan.IsDegenerate.Should().BeTrue();
        nan.OffsetX.Should().Be(0.0);
        nan.OffsetY.Should().Be(0.0);
    }

    [Fact]
    public void EstimateSubpixelPeak3x3_ExtremePeak_ShouldClampToHalfPixel()
    {
        // Peak well beyond +0.5 in x and -0.5 in y
        double F(double x, double y) => 10.0 - ((x - 2.0) * (x - 2.0)) - ((y + 2.0) * (y + 2.0));
        var peak = TemplateMatchCore.EstimateSubpixelPeak3x3(
            F(-1, -1), F(0, -1), F(1, -1),
            F(-1, 0),  F(0, 0),  F(1, 0),
            F(-1, 1),  F(0, 1),  F(1, 1));

        peak.OffsetX.Should().Be(0.5);
        peak.OffsetY.Should().Be(-0.5);
    }

    [Fact]
    public void CalculateIoU_ShouldHandleOverlapDisjointEmptyAndLargeCoords()
    {
        TemplateMatchCore.CalculateIoU(new TemplateMatchRect(0, 0, 10, 10), new TemplateMatchRect(0, 0, 10, 10)).Should().Be(1.0);
        TemplateMatchCore.CalculateIoU(new TemplateMatchRect(0, 0, 10, 10), new TemplateMatchRect(20, 20, 10, 10)).Should().Be(0.0);
        TemplateMatchCore.CalculateIoU(new TemplateMatchRect(0, 0, 10, 10), new TemplateMatchRect(5, 0, 10, 10)).Should().BeApproximately(50.0 / 150.0, 1e-12);
        TemplateMatchCore.CalculateIoU(new TemplateMatchRect(0, 0, 0, 10), new TemplateMatchRect(0, 0, 10, 10)).Should().Be(0.0);
        TemplateMatchCore.CalculateIoU(new TemplateMatchRect(0, 0, 50000, 50000), new TemplateMatchRect(0, 0, 50000, 50000)).Should().Be(1.0);
    }

    [Fact]
    public void SelectDeterministicNms_ShouldBeOrderInvariantAndTruncate()
    {
        var a = new TemplateMatchNmsBox(100, 100, 40, 40, Score: 0.90, NormalizedScore: 0.90, AngleDeg: 0, Scale: 1.0);
        var b = new TemplateMatchNmsBox(105, 105, 40, 40, Score: 0.85, NormalizedScore: 0.85, AngleDeg: 0, Scale: 1.0); // overlaps a
        var c = new TemplateMatchNmsBox(20, 20, 40, 40, Score: 0.90, NormalizedScore: 0.90, AngleDeg: 0, Scale: 1.0);   // ties a, smaller Y wins
        var d = new TemplateMatchNmsBox(200, 200, 40, 40, Score: 0.80, NormalizedScore: 0.80, AngleDeg: 0, Scale: 1.0);

        var run1 = TemplateMatchCore.SelectDeterministicNms([d, a, b, c], static x => x, 0.35, maxMatches: 2);
        var run2 = TemplateMatchCore.SelectDeterministicNms([b, c, d, a], static x => x, 0.35, maxMatches: 2);

        run1.Should().Equal(run2);
        run1.Should().HaveCount(2);
        run1[0].Should().Be(c);
        run1[1].Should().Be(a);
    }

    [Fact]
    public void BisectLineSegment_LongDiagonal_ShouldCapSpanPerSegment()
    {
        var shortSegs = TemplateMatchCore.BisectLineSegment(0, 0, 100, 200, maxSpan: 8192);
        shortSegs.Should().HaveCount(1);

        var longSegs = TemplateMatchCore.BisectLineSegment(0, 0, 25000, 20000, maxSpan: 8192);
        longSegs.Count.Should().BeGreaterThanOrEqualTo(4);
        longSegs.Should().AllSatisfy(seg =>
        {
            Math.Abs((long)seg.X2 - seg.X1).Should().BeLessThanOrEqualTo(8192);
            Math.Abs((long)seg.Y2 - seg.Y1).Should().BeLessThanOrEqualTo(8192);
        });
        longSegs.First().X1.Should().Be(0);
        longSegs.First().Y1.Should().Be(0);
        longSegs.Last().X2.Should().Be(25000);
        longSegs.Last().Y2.Should().Be(20000);
    }

    [Fact]
    public void ImageContractProvider_ThreePorts_ShouldCoverAll28VariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new TemplateMatchImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.TemplateMatching,
            ["Image", "Template", "Mask"],
            default);

        contracts.Should().HaveCount(3);
        contracts.Select(static c => c.InputPort).Should().BeEquivalentTo(["Image", "Template", "Mask"]);

        foreach (var contract in contracts)
        {
            contract.Variants.Should().HaveCount(28);
            contract.Variants.Should().NotContain(static v => v.Admission == ImageContractAdmission.Unknown);
            contract.Variants.Count(static v => v.Admission == ImageContractAdmission.Allowed).Should().Be(9);
            contract.Variants.Count(static v => v.Admission == ImageContractAdmission.Rejected).Should().Be(19);

            contract.Variants
                .Where(static v => v.Depth == "CV_32F" && v.Admission == ImageContractAdmission.Allowed)
                .Should().AllSatisfy(static v => v.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite));

            // Ensure no "MinMax" substring appears anywhere in contract metadata strings.
            contract.InputDepthPolicy.Should().NotContain("MinMax");
            contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
            contract.OutputDepthPolicy.Should().NotContain("MinMax");
            contract.DynamicRangePolicy.Should().NotContain("MinMax");
            foreach (var v in contract.Variants)
            {
                v.Condition.Should().NotContain("MinMax");
                v.ConversionPolicy.Should().NotContain("MinMax");
                v.OutputDepthPolicy.Should().NotContain("MinMax");
                v.DynamicRangePolicy.Should().NotContain("MinMax");
            }
        }
    }

    [Fact]
    public void Operator_ShouldDeclareImageContractProviderAndGenerationDependencies()
    {
        var providerAttr = typeof(TemplateMatchOperator)
            .GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(TemplateMatchImageContractProvider));

        var depTypes = typeof(TemplateMatchOperator)
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static d => d.DependencyType)
            .ToList();
        depTypes.Should().Contain(typeof(TemplateMatchCore));
        depTypes.Should().Contain(typeof(TemplateMatchImageContractProvider));
    }
}
