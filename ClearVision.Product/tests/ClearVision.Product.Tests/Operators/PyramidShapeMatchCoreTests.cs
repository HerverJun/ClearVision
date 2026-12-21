using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using MatcherResult = ClearVision.Product.Infrastructure.ImageProcessing.ShapeMatchResult;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PyramidShapeMatchCoreTests
{
    [Fact]
    public void TryParseAndValidateParameters_EmptyOperator_ShouldMatchMetadataDefaultsIncludingOar011AngleRange180()
    {
        var op = new Operator("pyr-defaults", OperatorType.PyramidShapeMatch, 0, 0);

        var ok = PyramidShapeMatchCore.TryParseAndValidateParameters(op, out var p, out var error);

        Assert.True(ok, error);
        Assert.Equal(string.Empty, p.TemplatePath);
        Assert.Equal(80.0, p.MinScore, 6);
        Assert.Equal("Template", p.MatchMode);
        Assert.Equal(180, p.AngleRange);
        Assert.Equal(5, p.AngleStep);
        Assert.Equal(3, p.PyramidLevels);
        Assert.Equal(30, p.MagnitudeThreshold);
        Assert.Equal(30.0, p.WeakThreshold, 6);
        Assert.Equal(60.0, p.StrongThreshold, 6);
        Assert.Equal(150, p.NumFeatures);
        Assert.Equal(4, p.SpreadT);
        Assert.Equal(10, p.MaxMatches);
        Assert.Equal("Hu+Fourier", p.DescriptorTypes);
        Assert.True(p.PreFilterArea);
        Assert.Equal(0.3, p.AreaTolerance, 6);
    }

    [Theory]
    [InlineData(5, 120, 120, 5)]
    [InlineData(4, 20, 20, 2)]
    [InlineData(5, 14, 14, 1)]
    [InlineData(3, 8, 40, 1)]
    [InlineData(3, 72, 96, 3)]
    [InlineData(4, 0, 32, 1)]
    public void ResolveEffectivePyramidLevels_ShouldFallbackWhenTopLevelBelowMinimumSide(
        int requestedLevels,
        int width,
        int height,
        int expectedLevels)
    {
        var effective = PyramidShapeMatchCore.ResolveEffectivePyramidLevels(requestedLevels, width, height);
        Assert.Equal(expectedLevels, effective);
    }

    [Fact]
    public void ResolveEffectivePyramidLevelsFromFeatureCounts_ShouldTrimUnderFeaturedCoarseLevels()
    {
        Assert.Equal(3, PyramidShapeMatchCore.ResolveEffectivePyramidLevelsFromFeatureCounts(3, new[] { 40, 18, 6 }));
        Assert.Equal(2, PyramidShapeMatchCore.ResolveEffectivePyramidLevelsFromFeatureCounts(3, new[] { 40, 12, 2 }));
        Assert.Equal(1, PyramidShapeMatchCore.ResolveEffectivePyramidLevelsFromFeatureCounts(4, new[] { 20, 1, 0, 0 }));
        Assert.Equal(1, PyramidShapeMatchCore.ResolveEffectivePyramidLevelsFromFeatureCounts(3, new[] { 0, 0, 0 }));
    }

    [Fact]
    public void BuildCacheKey_ShouldReactToEveryActiveTemplateAndShapeDescriptorParameter()
    {
        var baseOp = CreateOperator(("MatchMode", "Template", "enum"));
        Assert.True(PyramidShapeMatchCore.TryParseAndValidateParameters(baseOp, out var baseTmpl, out _));
        var baseKey = PyramidShapeMatchCore.BuildCacheKey(baseTmpl, "input:ABC");

        var variants = new (string Name, object Value, string Type)[]
        {
            ("AngleRange", 90, "int"),
            ("AngleStep", 10, "int"),
            ("PyramidLevels", 2, "int"),
            ("WeakThreshold", 25.5, "double"),
            ("StrongThreshold", 80.5, "double"),
            ("NumFeatures", 200, "int"),
            ("SpreadT", 6, "int"),
            ("MagnitudeThreshold", 45, "int")
        };

        foreach (var (name, value, type) in variants)
        {
            var op = CreateOperator(("MatchMode", "Template", "enum"), (name, value, type));
            Assert.True(PyramidShapeMatchCore.TryParseAndValidateParameters(op, out var p, out var err), err);
            var variantKey = PyramidShapeMatchCore.BuildCacheKey(p, "input:ABC");
            Assert.NotEqual(baseKey, variantKey);
        }

        Assert.NotEqual(baseKey, PyramidShapeMatchCore.BuildCacheKey(baseTmpl, "input:DEF"));

        var descOn03 = ParseValid(("MatchMode", "ShapeDescriptor", "enum"), ("PreFilterArea", true, "bool"), ("AreaTolerance", 0.3, "double"));
        var descOn05 = ParseValid(("MatchMode", "ShapeDescriptor", "enum"), ("PreFilterArea", true, "bool"), ("AreaTolerance", 0.5, "double"));
        var descOff03 = ParseValid(("MatchMode", "ShapeDescriptor", "enum"), ("PreFilterArea", false, "bool"), ("AreaTolerance", 0.3, "double"));
        var descOff99 = ParseValid(("MatchMode", "ShapeDescriptor", "enum"), ("PreFilterArea", false, "bool"), ("AreaTolerance", 9.9, "double"));
        var descHuOnly = ParseValid(("MatchMode", "ShapeDescriptor", "enum"), ("DescriptorTypes", "Hu", "enum"));

        var keyOn03 = PyramidShapeMatchCore.BuildCacheKey(descOn03, "file:t.png");
        Assert.NotEqual(keyOn03, PyramidShapeMatchCore.BuildCacheKey(descOn05, "file:t.png"));
        Assert.NotEqual(keyOn03, PyramidShapeMatchCore.BuildCacheKey(descOff03, "file:t.png"));
        Assert.NotEqual(keyOn03, PyramidShapeMatchCore.BuildCacheKey(descHuOnly, "file:t.png"));
        Assert.Equal(
            PyramidShapeMatchCore.BuildCacheKey(descOff03, "file:t.png"),
            PyramidShapeMatchCore.BuildCacheKey(descOff99, "file:t.png"));
    }

    [Fact]
    public void IsCandidateAreaAccepted_ShouldHonorPreFilterAreaSwitchAndAreaTolerance()
    {
        Assert.True(PyramidShapeMatchCore.IsCandidateAreaAccepted(1000.0, 1250.0, preFilterArea: true, areaTolerance: 0.3));
        Assert.False(PyramidShapeMatchCore.IsCandidateAreaAccepted(1000.0, 2100.0, preFilterArea: true, areaTolerance: 0.3));
        Assert.True(PyramidShapeMatchCore.IsCandidateAreaAccepted(1000.0, 2100.0, preFilterArea: false, areaTolerance: 0.05));
        Assert.True(PyramidShapeMatchCore.IsCandidateAreaAccepted(1000.0, 220.0, preFilterArea: false, areaTolerance: 0.05));
        Assert.False(PyramidShapeMatchCore.IsCandidateAreaAccepted(1000.0, -1.0, preFilterArea: false, areaTolerance: 0.3));
        Assert.False(PyramidShapeMatchCore.IsCandidateAreaAccepted(1000.0, double.NaN, preFilterArea: false, areaTolerance: 0.3));
    }

    [Fact]
    public void FourierDescriptors_AndSafeScale_ShouldGuardShortAndDegenerateZeroEnergyContours()
    {
        Assert.False(PyramidShapeMatchCore.TryComputeFourierDescriptors(Array.Empty<(double, double)>(), 10, out var empty));
        Assert.Empty(empty);

        var twoPoints = new (double X, double Y)[] { (1.0, 2.0), (5.0, 6.0) };
        Assert.False(PyramidShapeMatchCore.TryComputeFourierDescriptors(twoPoints, 10, out _));

        var collapsed = new (double X, double Y)[] { (10.0, 10.0), (10.0, 10.0), (10.0, 10.0), (10.0, 10.0) };
        Assert.False(PyramidShapeMatchCore.TryComputeFourierDescriptors(collapsed, 10, out _));

        Assert.True(double.IsPositiveInfinity(PyramidShapeMatchCore.ComputeFourierDistance(empty, empty)));
        Assert.Equal(0.0, PyramidShapeMatchCore.ComputeShapeDescriptorScore(useHu: false, useFourier: true, 0.0, double.PositiveInfinity), 6);

        var baseSquare = BuildRectangleContour(cx: 40.0, cy: 50.0, halfW: 20.0, halfH: 12.0, samplesPerSide: 8);
        var scaledShifted = BuildRectangleContour(cx: 150.0, cy: 190.0, halfW: 40.0, halfH: 24.0, samplesPerSide: 8);
        Assert.True(PyramidShapeMatchCore.TryComputeFourierDescriptors(baseSquare, 10, out var f1));
        Assert.True(PyramidShapeMatchCore.TryComputeFourierDescriptors(scaledShifted, 10, out var f2));

        var dist = PyramidShapeMatchCore.ComputeFourierDistance(f1, f2);
        Assert.InRange(dist, 0.0, 1e-6);
        Assert.InRange(PyramidShapeMatchCore.ComputeShapeDescriptorScore(false, true, 0.0, dist), 99.99, 100.0);

        Assert.Equal(1.0f, PyramidShapeMatchCore.ComputeSafeScaleRatio(0.0, 0.0));
        Assert.Equal(2.0f, PyramidShapeMatchCore.ComputeSafeScaleRatio(0.0, 0.0, templatePerimeter: 40.0, candidatePerimeter: 80.0), 3);
        Assert.Equal(1.5f, PyramidShapeMatchCore.ComputeSafeScaleRatio(100.0, 225.0), 3);

        var huA = PyramidShapeMatchCore.TransformHuMoments(new[] { 0.28, 0.021, 0.013, 0.0011, 2.3e-6, 1.6e-4, -6.5e-7 });
        var huB = PyramidShapeMatchCore.TransformHuMoments(new[] { 0.28, 0.021, 0.013, 0.0011, 2.3e-6, 1.6e-4, +1.5e-8 });
        var nearZeroFlipDist = PyramidShapeMatchCore.ComputeHuDistance(huA, huB);
        Assert.InRange(nearZeroFlipDist, 0.0, 0.40);
    }

    [Theory]
    [InlineData("MinScore", "NaN", "double")]
    [InlineData("MinScore", "Infinity", "double")]
    [InlineData("WeakThreshold", "NaN", "double")]
    [InlineData("StrongThreshold", "-Infinity", "double")]
    [InlineData("WeakThreshold", 80.0, "double")]
    [InlineData("MaxMatches", 0, "int")]
    [InlineData("MagnitudeThreshold", 256, "int")]
    public void ValidateParameters_TemplateMode_ShouldRejectNonFiniteOutOfRangeAndInvertedHysteresis(
        string paramName,
        object invalidValue,
        string dataType)
    {
        var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);
        var op = CreateOperator(
            ("MatchMode", "Template", "enum"),
            ("StrongThreshold", 60.0, "double"),
            (paramName, invalidValue, dataType));

        var validation = sut.ValidateParameters(op);
        Assert.False(validation.IsValid);
    }

    [Fact]
    public void ValidateParameters_ShouldSkipIgnoredParametersAcrossModes()
    {
        var sut = new PyramidShapeMatchOperator(NullLogger<PyramidShapeMatchOperator>.Instance);

        var templateWithBrokenShapeParams = CreateOperator(
            ("MatchMode", "Template", "enum"),
            ("DescriptorTypes", "InvalidDesc", "enum"),
            ("AreaTolerance", "NaN", "double"));
        Assert.True(sut.ValidateParameters(templateWithBrokenShapeParams).IsValid);

        var shapeWithBrokenTemplateParams = CreateOperator(
            ("MatchMode", "ShapeDescriptor", "enum"),
            ("PyramidLevels", 99, "int"),
            ("NumFeatures", 5, "int"),
            ("WeakThreshold", 200.0, "double"),
            ("StrongThreshold", 20.0, "double"),
            ("AngleRange", 999, "int"),
            ("SpreadT", 0, "int"));
        Assert.True(sut.ValidateParameters(shapeWithBrokenTemplateParams).IsValid);

        var shapePreFilterOffWithBrokenAreaTol = CreateOperator(
            ("MatchMode", "ShapeDescriptor", "enum"),
            ("PreFilterArea", false, "bool"),
            ("AreaTolerance", "Infinity", "double"));
        Assert.True(sut.ValidateParameters(shapePreFilterOffWithBrokenAreaTol).IsValid);

        var shapePreFilterOnWithBrokenAreaTol = CreateOperator(
            ("MatchMode", "ShapeDescriptor", "enum"),
            ("PreFilterArea", true, "bool"),
            ("AreaTolerance", "NaN", "double"));
        Assert.False(sut.ValidateParameters(shapePreFilterOnWithBrokenAreaTol).IsValid);
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersionGenerationDependenciesAndDualModeParameterRules()
    {
        var deps = typeof(PyramidShapeMatchOperator)
            .GetCustomAttributes(typeof(OperatorGenerationDependencyAttribute), inherit: false)
            .Cast<OperatorGenerationDependencyAttribute>()
            .Select(attr => attr.DependencyType)
            .ToArray();

        Assert.Contains(typeof(PyramidShapeMatchCore), deps);
        Assert.Contains(typeof(PyramidShapeMatchImageContractProvider), deps);
        Assert.Contains(typeof(ImageContractVariantFactory), deps);
        Assert.Contains(typeof(ImageInputRuntimeContractEvaluator), deps);
        Assert.Contains(typeof(OperatorImageDepthHelper), deps);
        Assert.Contains(typeof(TemplateMatcher), deps);
        Assert.Contains(typeof(LineModShapeMatcher), deps);
        Assert.Contains(typeof(ShapeDescriptorMatcher), deps);
        Assert.Contains(typeof(MatcherResult), deps);
        Assert.Contains(typeof(ResourceFingerprint), deps);

        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.PyramidShapeMatch);
        Assert.Equal("1.2.0", metadata.Version);

        var templatePathParam = metadata.Parameters.Single(p => p.Name == "TemplatePath");
        Assert.False(templatePathParam.IsRequired);

        var templatePathRule = metadata.ParameterConstraints.Single(c => c.Parameter == "TemplatePath");
        Assert.Equal(OperatorParameterRequiredPolicies.Optional, templatePathRule.RequiredPolicy);
        Assert.Equal("template_resource", templatePathRule.ResourceKind);
        Assert.Contains("Template", templatePathRule.SatisfiedByInputPorts ?? Array.Empty<string>());

        var templateOnlyParams = new[]
        {
            "AngleRange", "AngleStep", "PyramidLevels", "MagnitudeThreshold",
            "WeakThreshold", "StrongThreshold", "NumFeatures", "SpreadT"
        };

        var tmplStates = ResolveStates(metadata, new Dictionary<string, object?> { ["MatchMode"] = "Template" });
        foreach (var name in templateOnlyParams)
            AssertActive(tmplStates[name]);
        AssertInactive(tmplStates["DescriptorTypes"]);
        AssertInactive(tmplStates["PreFilterArea"]);
        AssertInactive(tmplStates["AreaTolerance"]);

        var descPreFilterOn = ResolveStates(metadata, new Dictionary<string, object?>
        {
            ["MatchMode"] = "ShapeDescriptor",
            ["PreFilterArea"] = true
        });
        foreach (var name in templateOnlyParams)
            AssertInactive(descPreFilterOn[name]);
        AssertActive(descPreFilterOn["DescriptorTypes"]);
        AssertActive(descPreFilterOn["PreFilterArea"]);
        AssertActive(descPreFilterOn["AreaTolerance"]);

        var descPreFilterOff = ResolveStates(metadata, new Dictionary<string, object?>
        {
            ["MatchMode"] = "ShapeDescriptor",
            ["PreFilterArea"] = false
        });
        AssertActive(descPreFilterOff["DescriptorTypes"]);
        AssertActive(descPreFilterOff["PreFilterArea"]);
        AssertInactive(descPreFilterOff["AreaTolerance"]);
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclare56ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new PyramidShapeMatchImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.PyramidShapeMatch, ["Image", "Template"], OperatorLifecycle.Stable);

        Assert.Equal(2, contracts.Count);
        var allVariants = contracts.SelectMany(c => c.Variants).ToArray();
        Assert.Equal(56, allVariants.Length);

        foreach (var contract in contracts)
        {
            Assert.Equal(28, contract.Variants.Count);
            Assert.DoesNotContain("MinMax", contract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);

            foreach (var v in contract.Variants)
            {
                Assert.NotEqual(ImageContractVerification.Unknown, v.Verification);
                Assert.DoesNotContain("MinMax", v.ConversionPolicy, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("MinMax", v.OutputDepthPolicy, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("MinMax", v.DynamicRangePolicy, StringComparison.OrdinalIgnoreCase);

                if (v.Channels == 2 && v.Depth is "CV_8U" or "CV_16U" or "CV_16S" or "CV_32F" or "CV_64F")
                {
                    Assert.Equal(ImageContractAdmission.Rejected, v.Admission);
                    Assert.Equal("IMAGE_CHANNELS_UNSUPPORTED", v.FailureCode);
                }
                else if (v.Depth is "CV_8S" or "CV_32S")
                {
                    Assert.Equal(ImageContractAdmission.Rejected, v.Admission);
                    Assert.Equal("IMAGE_DEPTH_UNSUPPORTED", v.FailureCode);
                }
                else
                {
                    Assert.Equal(ImageContractAdmission.Allowed, v.Admission);
                    if (v.Depth is "CV_32F" or "CV_64F")
                    {
                        Assert.Equal(ImageContractInputValuePolicy.RejectNonFinite, v.InputValuePolicy);
                        Assert.Equal("IMAGE_NONFINITE_INPUT", v.FailureCode);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("MinScore", "1,000", "double")]
    [InlineData("WeakThreshold", "1,00.5", "double")]
    [InlineData("StrongThreshold", true, "double")]
    [InlineData("MinScore", false, "double")]
    [InlineData("MaxMatches", true, "int")]
    public void TryParseAndValidateParameters_ShouldRejectThousandsSeparatorsAndBooleans(
        string paramName,
        object invalidValue,
        string dataType)
    {
        var op = CreateOperator(("MatchMode", "Template", "enum"), (paramName, invalidValue, dataType));
        Assert.False(PyramidShapeMatchCore.TryParseAndValidateParameters(op, out _, out _));
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlaceRejectConflictsAndPreserveExtensionKeys()
    {
        var dummyImg = new object();
        var dummyTmpl = new object();
        var inputs = new Dictionary<string, object>
        {
            ["image"] = dummyImg,
            ["TEMPLATE"] = dummyTmpl,
            ["MinScore"] = 75.0,
            ["MatchMode"] = "Template",
            ["__spatial_context__"] = "ctx"
        };

        var ok = PyramidShapeMatchCore.TryNormalizeInputPorts(inputs, out var err);
        Assert.True(ok, err);
        Assert.Same(dummyImg, inputs["Image"]);
        Assert.Same(dummyTmpl, inputs["Template"]);
        Assert.Equal(75.0, inputs["MinScore"]);
        Assert.Equal("Template", inputs["MatchMode"]);
        Assert.Equal("ctx", inputs["__spatial_context__"]);

        var conflict = new Dictionary<string, object>
        {
            ["Image"] = dummyImg,
            ["image"] = dummyTmpl
        };
        Assert.False(PyramidShapeMatchCore.TryNormalizeInputPorts(conflict, out var conflictErr));
        Assert.NotEmpty(conflictErr);
    }

    [Fact]
    public void BisectLineSegment_ShouldSplitLongSpansBelowThreshold()
    {
        var segs = PyramidShapeMatchCore.BisectLineSegment(0, 0, 20000, 1000, maxSpan: 8192);
        Assert.True(segs.Count >= 4);
        Assert.Equal(0, segs[0].X1);
        Assert.Equal(20000, segs[^1].X2);
        foreach (var seg in segs)
        {
            Assert.True(Math.Abs((long)seg.X2 - seg.X1) <= 8192);
            Assert.True(Math.Abs((long)seg.Y2 - seg.Y1) <= 8192);
        }
    }

    private static Dictionary<string, OperatorParameterConstraintState> ResolveStates(
        OperatorMetadata metadata,
        IReadOnlyDictionary<string, object?> values) =>
        OperatorParameterConstraintEvaluator.ResolveStates(metadata, values)
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

    private static void AssertActive(OperatorParameterConstraintState state)
    {
        Assert.False(state.EffectiveDisabled, $"{state.Constraint.Parameter} should be enabled");
        Assert.True(state.EffectiveVisible, $"{state.Constraint.Parameter} should be visible");
        Assert.False(state.EffectiveIgnored, $"{state.Constraint.Parameter} should not be ignored");
    }

    private static void AssertInactive(OperatorParameterConstraintState state)
    {
        Assert.True(state.EffectiveDisabled, $"{state.Constraint.Parameter} should be disabled");
        Assert.False(state.EffectiveVisible, $"{state.Constraint.Parameter} should be hidden");
        Assert.True(state.EffectiveIgnored, $"{state.Constraint.Parameter} should be ignored");
    }

    private static Operator CreateOperator(params (string Name, object Value, string DataType)[] parameters)
    {
        var op = new Operator("pyr-test", OperatorType.PyramidShapeMatch, 0, 0);
        var deduplicated = new Dictionary<string, (object Value, string DataType)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value, dataType) in parameters)
            deduplicated[name] = (value, dataType);
        foreach (var (name, (value, dataType)) in deduplicated)
            op.AddParameter(TestHelpers.CreateParameter(name, value, dataType));
        return op;
    }

    private static PyramidShapeMatchCore.PyramidShapeMatchParameters ParseValid(params (string Name, object Value, string DataType)[] parameters)
    {
        var op = CreateOperator(parameters);
        Assert.True(PyramidShapeMatchCore.TryParseAndValidateParameters(op, out var parsed, out var err), err);
        return parsed;
    }

    private static (double X, double Y)[] BuildRectangleContour(double cx, double cy, double halfW, double halfH, int samplesPerSide)
    {
        var pts = new List<(double X, double Y)>(samplesPerSide * 4);
        for (var i = 0; i < samplesPerSide; i++)
        {
            var t = (double)i / samplesPerSide;
            pts.Add((cx - halfW + (2 * halfW * t), cy - halfH));
        }
        for (var i = 0; i < samplesPerSide; i++)
        {
            var t = (double)i / samplesPerSide;
            pts.Add((cx + halfW, cy - halfH + (2 * halfH * t)));
        }
        for (var i = 0; i < samplesPerSide; i++)
        {
            var t = (double)i / samplesPerSide;
            pts.Add((cx + halfW - (2 * halfW * t), cy + halfH));
        }
        for (var i = 0; i < samplesPerSide; i++)
        {
            var t = (double)i / samplesPerSide;
            pts.Add((cx - halfW, cy + halfH - (2 * halfH * t)));
        }
        return pts.ToArray();
    }
}
