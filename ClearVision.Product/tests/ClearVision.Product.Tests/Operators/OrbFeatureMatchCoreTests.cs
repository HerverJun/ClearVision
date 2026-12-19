// OrbFeatureMatchCoreTests.cs
// ORB 特征匹配纯托管核心单元测试（零 OpenCV P/Invoke 依赖，可在 Linux/Windows 全平台直接实跑）

using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class OrbFeatureMatchCoreTests
{
    [Fact]
    public void DefaultParameters_ShouldMatchOperatorParamMetadataDefaultsAndBounds()
    {
        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.OrbFeatureMatch);
        var byName = metadata.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        var op = new Operator("orb-defaults", OperatorType.OrbFeatureMatch, 0, 0);
        var ok = OrbFeatureMatchCore.TryResolveParameters(op, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.TemplatePath.Should().Be(byName["TemplatePath"].DefaultValue?.ToString() ?? string.Empty);
        byName["TemplatePath"].IsRequired.Should().BeFalse();

        parsed.MaxFeatures.Should().Be(Convert.ToInt32(byName["MaxFeatures"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.ScaleFactor.Should().Be(Convert.ToDouble(byName["ScaleFactor"].DefaultValue, CultureInfo.InvariantCulture));
        Convert.ToDouble(byName["ScaleFactor"].MinValue, CultureInfo.InvariantCulture).Should().BeGreaterThan(1.0);
        Convert.ToDouble(byName["ScaleFactor"].MaxValue, CultureInfo.InvariantCulture).Should().Be(2.0);

        parsed.NLevels.Should().Be(Convert.ToInt32(byName["NLevels"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.EdgeThreshold.Should().Be(Convert.ToInt32(byName["EdgeThreshold"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.EnableSymmetryTest.Should().Be(Convert.ToBoolean(byName["EnableSymmetryTest"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.MinMatchCount.Should().Be(Convert.ToInt32(byName["MinMatchCount"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.EnableCandidateProfile.Should().Be(Convert.ToBoolean(byName["EnableCandidateProfile"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.CandidateProfile.Should().Be(byName["CandidateProfile"].DefaultValue?.ToString());
        parsed.CandidateProfileApplied.Should().BeFalse();
        parsed.MatchRatio.Should().Be(Convert.ToDouble(byName["MatchRatio"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.RansacThreshold.Should().Be(Convert.ToDouble(byName["RansacThreshold"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.MinInlierRatio.Should().Be(Convert.ToDouble(byName["MinInlierRatio"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.AllowCenterOnlyProjection.Should().Be(Convert.ToBoolean(byName["AllowCenterOnlyProjection"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.FastThreshold.Should().Be(Convert.ToInt32(byName["FastThreshold"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.CanonicalOriginMode.Should().Be(byName["OriginMode"].DefaultValue?.ToString());
        parsed.OriginX.Should().Be(Convert.ToDouble(byName["OriginX"].DefaultValue, CultureInfo.InvariantCulture));
        parsed.OriginY.Should().Be(Convert.ToDouble(byName["OriginY"].DefaultValue, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareDependenciesSingleCnfRulesAndTemplatePortExemption()
    {
        var contractAttr = typeof(OrbFeatureMatchOperator).GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(OrbFeatureMatchImageContractProvider));

        var depAttrs = typeof(OrbFeatureMatchOperator)
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .ToArray();
        var depTypes = depAttrs.Where(d => d.DependencyType != null).Select(d => d.DependencyType!).ToArray();
        depTypes.Should().Contain(typeof(OrbFeatureMatchCore));
        depTypes.Should().Contain(typeof(OrbFeatureMatchImageContractProvider));
        depTypes.Should().Contain(typeof(FeatureMatchOperatorBase));
        depTypes.Should().Contain(typeof(OperatorImageDepthHelper));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));

        var metadata = new OperatorMetadataScanner().Scan().Single(item => item.Type == OperatorType.OrbFeatureMatch);

        // 单参数最多只允许 1 条 CNF [OperatorParameterRule]
        metadata.ParameterConstraints
            .GroupBy(c => c.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);

        var templateConstraint = metadata.ParameterConstraints.Single(c => c.Parameter == "TemplatePath");
        templateConstraint.SatisfiedByInputPorts.Should().Equal("Template");
        templateConstraint.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicies.Optional);

        var profileConstraint = metadata.ParameterConstraints.Single(c => c.Parameter == "CandidateProfile");
        profileConstraint.DisabledWhen.Should().NotBeNull();
        profileConstraint.HiddenWhen.Should().NotBeNull();
        profileConstraint.IgnoredWhen.Should().NotBeNull();

        var originXConstraint = metadata.ParameterConstraints.Single(c => c.Parameter == "OriginX");
        var originYConstraint = metadata.ParameterConstraints.Single(c => c.Parameter == "OriginY");
        originXConstraint.IgnoredWhen.Should().NotBeNull();
        originYConstraint.IgnoredWhen.Should().NotBeNull();

        var defaultStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?>
            {
                ["EnableCandidateProfile"] = false,
                ["OriginMode"] = "Center"
            });
        defaultStates.Single(s => s.Constraint.Parameter == "CandidateProfile").EffectiveIgnored.Should().BeTrue();
        defaultStates.Single(s => s.Constraint.Parameter == "OriginX").EffectiveIgnored.Should().BeTrue();
        defaultStates.Single(s => s.Constraint.Parameter == "OriginY").EffectiveIgnored.Should().BeTrue();

        var activeStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?>
            {
                ["EnableCandidateProfile"] = true,
                ["OriginMode"] = "Custom"
            });
        activeStates.Single(s => s.Constraint.Parameter == "CandidateProfile").EffectiveIgnored.Should().BeFalse();
        activeStates.Single(s => s.Constraint.Parameter == "OriginX").EffectiveIgnored.Should().BeFalse();
        activeStates.Single(s => s.Constraint.Parameter == "OriginY").EffectiveIgnored.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/nonexistent/offline/template_not_on_disk.png")]
    public void ValidateParameters_ShouldExemptEmptyOrOfflineTemplatePathForInputPortSatisfaction(string? templatePath)
    {
        var sut = new OrbFeatureMatchOperator(NullLogger<OrbFeatureMatchOperator>.Instance);
        var op = new Operator("orb", OperatorType.OrbFeatureMatch, 0, 0);
        op.AddParameter(CreateRawParam("TemplatePath", templatePath, "file"));

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        OrbFeatureMatchCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
        resolved.TemplatePath.Should().Be((templatePath ?? string.Empty).Trim());
    }

    [Fact]
    public void TryResolveParameters_ShouldUseInvariantCultureAndRejectThousandsBoolNonFiniteFractionalIntAndDuplicates()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            var validOp = new Operator("orb-de", OperatorType.OrbFeatureMatch, 0, 0);
            validOp.AddParameter(CreateRawParam("ScaleFactor", "1.35", "double"));
            validOp.AddParameter(CreateRawParam("MatchRatio", "0.80", "double"));
            validOp.AddParameter(CreateRawParam("OriginMode", "Custom|自定义", "enum"));
            validOp.AddParameter(CreateRawParam("OriginX", "-12.5", "double"));
            validOp.AddParameter(CreateRawParam("OriginY", "34.75", "double"));

            OrbFeatureMatchCore.TryResolveParameters(validOp, out var parsed, out var err).Should().BeTrue(err);
            parsed.ScaleFactor.Should().Be(1.35);
            parsed.MatchRatio.Should().Be(0.80);
            parsed.OriginX.Should().Be(-12.5);
            parsed.OriginY.Should().Be(34.75);

            // 逗号小数/千分位在关闭 AllowThousands 的 InvariantCulture 下必须拒绝
            var commaScaleOp = new Operator("orb-comma", OperatorType.OrbFeatureMatch, 0, 0);
            commaScaleOp.AddParameter(CreateRawParam("ScaleFactor", "1,25", "double"));
            OrbFeatureMatchCore.ValidateParameters(commaScaleOp).IsValid.Should().BeFalse();

            var thousandsIntOp = new Operator("orb-thousands", OperatorType.OrbFeatureMatch, 0, 0);
            thousandsIntOp.AddParameter(CreateRawParam("MaxFeatures", "1,000", "int"));
            OrbFeatureMatchCore.ValidateParameters(thousandsIntOp).IsValid.Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        // 拒绝 bool 伪造为数值
        var boolAsNumericOp = new Operator("orb-bool-num", OperatorType.OrbFeatureMatch, 0, 0);
        boolAsNumericOp.AddParameter(CreateRawParam("MaxFeatures", true, "int"));
        OrbFeatureMatchCore.ValidateParameters(boolAsNumericOp).IsValid.Should().BeFalse();

        // 拒绝整型带小数
        foreach (var fractional in new object[] { 10.5, "10.5", ParseJsonElement("10.5") })
        {
            var fracOp = new Operator("orb-frac", OperatorType.OrbFeatureMatch, 0, 0);
            fracOp.AddParameter(CreateRawParam("MinMatchCount", fractional, "int"));
            OrbFeatureMatchCore.ValidateParameters(fracOp).IsValid.Should().BeFalse();
        }

        // 拒绝 NaN / ±Infinity（含原始 boxed double/float、字符串与损坏 ValueJson）
        foreach (var nonFiniteBoxed in new object[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, float.NaN, float.PositiveInfinity })
        {
            OrbFeatureMatchCore.TryReadStrictDoubleValue(nonFiniteBoxed, out _).Should().BeFalse();
            OrbFeatureMatchCore.TryReadStrictIntValue(nonFiniteBoxed, out _).Should().BeFalse();
        }

        foreach (var nonFiniteText in new[] { "NaN", "Infinity", "-Infinity" })
        {
            var nanOp = new Operator("orb-nan", OperatorType.OrbFeatureMatch, 0, 0);
            nanOp.AddParameter(CreateRawParam("RansacThreshold", nonFiniteText, "double"));
            OrbFeatureMatchCore.ValidateParameters(nanOp).IsValid.Should().BeFalse();
        }

        var malformedJsonOp = new Operator("orb-malformed-json", OperatorType.OrbFeatureMatch, 0, 0);
        malformedJsonOp.AddParameter(CreateRawJsonParam("RansacThreshold", "NaN", "double"));
        OrbFeatureMatchCore.ValidateParameters(malformedJsonOp).IsValid.Should().BeFalse();

        // 拒绝重复同名参数（大小写无关）
        var dupOp = new Operator("orb-dup", OperatorType.OrbFeatureMatch, 0, 0);
        dupOp.AddParameter(CreateRawParam("MaxFeatures", 500, "int"));
        dupOp.AddParameter(CreateRawParam("maxfeatures", 600, "int"));
        OrbFeatureMatchCore.ValidateParameters(dupOp).IsValid.Should().BeFalse();
        OrbFeatureMatchCore.TryResolveParameters(dupOp, out _, out var dupError).Should().BeFalse();
        dupError.Should().Contain("Duplicate");
    }

    [Theory]
    [InlineData(1.0, false)]
    [InlineData(1.00000001, false)] // 转 float 后坍缩为 1.0f，会导致 ORB 金字塔零缩放退化
    [InlineData(0.95, false)]
    [InlineData(0.0, false)]
    [InlineData(-1.2, false)]
    [InlineData(2.0001, false)]
    [InlineData(1.01, true)]
    [InlineData(1.2, true)]
    [InlineData(2.0, true)]
    public void ScaleFactor_ShouldStrictlyRequireGreaterThanOneInFloatDomainAndAtMostTwo(double scaleFactor, bool expectedValid)
    {
        var op = new Operator("orb-scale", OperatorType.OrbFeatureMatch, 0, 0);
        op.AddParameter(CreateRawParam("ScaleFactor", scaleFactor, "double"));

        OrbFeatureMatchCore.ValidateParameters(op).IsValid.Should().Be(expectedValid);
        OrbFeatureMatchCore.TryResolveParameters(op, out _, out _).Should().Be(expectedValid);
    }

    [Fact]
    public void ConditionalParameters_CandidateProfileAndCustomOrigin_ShouldBePhysicallyIsolatedWhenInactive()
    {
        // EnableCandidateProfile == false 且 OriginMode != Custom 时，脏 CandidateProfile / OriginX / OriginY 完全隔离
        var isolatedOp = new Operator("orb-isolated", OperatorType.OrbFeatureMatch, 0, 0);
        isolatedOp.AddParameter(CreateRawParam("EnableCandidateProfile", false, "bool"));
        isolatedOp.AddParameter(CreateRawParam("CandidateProfile", "TOTALLY_INVALID_PROFILE", "enum"));
        isolatedOp.AddParameter(CreateRawParam("OriginMode", "TopLeft|左上角", "enum"));
        isolatedOp.AddParameter(CreateRawJsonParam("OriginX", "NaN", "double"));
        isolatedOp.AddParameter(CreateRawParam("OriginY", "dirty_not_a_float", "double"));

        OrbFeatureMatchCore.ValidateParameters(isolatedOp).IsValid.Should().BeTrue();
        OrbFeatureMatchCore.TryResolveParameters(isolatedOp, out var resolved, out var err).Should().BeTrue(err);
        resolved.EnableCandidateProfile.Should().BeFalse();
        resolved.CandidateProfile.Should().Be("default");
        resolved.CandidateProfileApplied.Should().BeFalse();
        resolved.OriginMode.Should().Be(OrbFeatureMatchOriginMode.TopLeft);
        resolved.CanonicalOriginMode.Should().Be("TopLeft");
        resolved.OriginX.Should().Be(0.0);
        resolved.OriginY.Should().Be(0.0);
        OrbFeatureMatchCore.ResolveReferenceOrigin(resolved, 160, 120).Should().Be(new OrbFeatureMatchPoint2D(0.0, 0.0));

        // EnableCandidateProfile == true 时严格校验枚举并应用预设覆盖
        var activeProfileOp = new Operator("orb-profile-active", OperatorType.OrbFeatureMatch, 0, 0);
        activeProfileOp.AddParameter(CreateRawParam("EnableCandidateProfile", true, "bool"));
        activeProfileOp.AddParameter(CreateRawParam("CandidateProfile", " replay_safe_dense_strict|ORB高密严格回放配置 ", "enum"));
        activeProfileOp.AddParameter(CreateRawParam("AllowCenterOnlyProjection", true, "bool"));

        OrbFeatureMatchCore.TryResolveParameters(activeProfileOp, out var applied, out var applyErr).Should().BeTrue(applyErr);
        applied.CandidateProfile.Should().Be("replay_safe_dense_strict");
        applied.CandidateProfileApplied.Should().BeTrue();
        applied.MaxFeatures.Should().Be(2000);
        applied.EdgeThreshold.Should().Be(10);
        applied.MinMatchCount.Should().Be(6);
        applied.MatchRatio.Should().Be(0.70);
        applied.RansacThreshold.Should().Be(7.0);
        applied.MinInlierRatio.Should().Be(0.25);
        applied.AllowCenterOnlyProjection.Should().BeFalse();
        applied.FastThreshold.Should().Be(16);

        var invalidActiveProfileOp = new Operator("orb-profile-bad", OperatorType.OrbFeatureMatch, 0, 0);
        invalidActiveProfileOp.AddParameter(CreateRawParam("EnableCandidateProfile", true, "bool"));
        invalidActiveProfileOp.AddParameter(CreateRawParam("CandidateProfile", "bad_profile", "enum"));
        OrbFeatureMatchCore.ValidateParameters(invalidActiveProfileOp).IsValid.Should().BeFalse();
        OrbFeatureMatchCore.TryResolveParameters(invalidActiveProfileOp, out _, out _).Should().BeFalse();

        // OriginMode == Custom 时严格拒绝非有限 OriginX / OriginY
        var invalidCustomOriginOp = new Operator("orb-origin-bad", OperatorType.OrbFeatureMatch, 0, 0);
        invalidCustomOriginOp.AddParameter(CreateRawParam("OriginMode", "Custom", "enum"));
        invalidCustomOriginOp.AddParameter(CreateRawParam("OriginX", "Infinity", "double"));
        invalidCustomOriginOp.AddParameter(CreateRawParam("OriginY", 12.0, "double"));
        OrbFeatureMatchCore.ValidateParameters(invalidCustomOriginOp).IsValid.Should().BeFalse();
        OrbFeatureMatchCore.TryResolveParameters(invalidCustomOriginOp, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(5000.0, 5000.0, 1.0)]
    [InlineData(5000.0, 5000.0, 1e-4)]   // 模拟 Frobenius 归一化后 h22=1e-4、raw det(H)=1e-12 临界场景
    [InlineData(50000.0, 50000.0, 1e-5)] // raw det(H)=1e-15 << 1e-12，传统 raw det(H) 会误报奇异！
    public void VerifyHomography_WithLargeTranslationAndHomogeneousScaling_ShouldPassWithoutSingularityFalsePositive(
        double offsetX,
        double offsetY,
        double homogeneousScale)
    {
        const int templateW = 160;
        const int templateH = 120;
        var searchW = (int)offsetX + 600;
        var searchH = (int)offsetY + 600;

        var h = new double[3, 3]
        {
            { homogeneousScale * 1.0, 0.0, homogeneousScale * offsetX },
            { 0.0, homogeneousScale * 1.0, homogeneousScale * offsetY },
            { 0.0, 0.0, homogeneousScale * 1.0 }
        };

        var (tplPts, scnPts, inliers) = BuildCorrespondences(h, count: 12, templateW, templateH);
        var customOrigin = new OrbFeatureMatchPoint2D(35.0, 46.0);

        var result = OrbFeatureMatchCore.VerifyHomography(
            h,
            tplPts,
            scnPts,
            inliers,
            templateW,
            templateH,
            searchW,
            searchH,
            customOrigin,
            ransacThreshold: 5.0,
            minMatchCount: 6,
            minInliers: 6,
            minInlierRatio: 0.25,
            allowCenterOnlyProjection: false);

        result.VerificationPassed.Should().BeTrue(result.FailureReason);
        result.IsQuadrilateralGeometryValid.Should().BeTrue();
        result.CornersValid.Should().BeTrue();
        result.CornersInsideCount.Should().Be(4);
        result.ProjectedCenterInside.Should().BeTrue();
        result.AreaRatio.Should().BeApproximately(1.0, 1e-9);
        result.MeanReprojectionError.Should().BeApproximately(0.0, 1e-9);
        result.MaxReprojectionError.Should().BeApproximately(0.0, 1e-9);
        result.ProjectedReferenceOrigin.X.Should().BeApproximately(offsetX + 35.0, 1e-7);
        result.ProjectedReferenceOrigin.Y.Should().BeApproximately(offsetY + 46.0, 1e-7);
        result.VerificationScore.Should().BeApproximately(1.0, 1e-9);
        result.FailureReason.Should().BeEmpty();
    }

    [Fact]
    public void VerifyHomography_ShouldRejectHorizonFlipMirrorReflectionSingularCollapseAndExtremeArea()
    {
        const int templateW = 100;
        const int templateH = 80;
        const int searchW = 800;
        const int searchH = 600;
        var origin = new OrbFeatureMatchPoint2D(50.0, 40.0);

        // 1. 跨越无穷远消隐线：w(0,0) = +1 > 0，而 w(100,0) = -1 < 0（齐次分母变号射影翻转）
        var horizonFlipH = new double[3, 3]
        {
            { 1.0, 0.0, 200.0 },
            { 0.0, 1.0, 200.0 },
            { -0.02, 0.0, 1.0 }
        };
        var interiorPts = new[]
        {
            new OrbFeatureMatchPoint2D(5, 10),
            new OrbFeatureMatchPoint2D(20, 10),
            new OrbFeatureMatchPoint2D(20, 30),
            new OrbFeatureMatchPoint2D(5, 30),
            new OrbFeatureMatchPoint2D(12, 20),
            new OrbFeatureMatchPoint2D(18, 25)
        };
        var horizonScnPts = interiorPts.Select(p =>
        {
            OrbFeatureMatchCore.TryProjectPoint(horizonFlipH, p.X, p.Y, out var q).Should().BeTrue();
            return q;
        }).ToArray();
        var flags6 = Enumerable.Repeat(true, 6).ToArray();

        var horizonRes = OrbFeatureMatchCore.VerifyHomography(
            horizonFlipH, interiorPts, horizonScnPts, flags6,
            templateW, templateH, searchW, searchH, origin,
            ransacThreshold: 5.0, minMatchCount: 4, minInliers: 4, minInlierRatio: 0.25, allowCenterOnlyProjection: false);
        horizonRes.VerificationPassed.Should().BeFalse();
        horizonRes.IsQuadrilateralGeometryValid.Should().BeFalse();
        horizonRes.FailureReason.Should().Be("Projected quadrilateral is invalid.");
        horizonRes.Corners.Should().BeEmpty();

        // 2. 镜像反射（x' = -x + 300, y' = y + 100）：2x2 Schur 雅可比 detJ = -1 < 0 且有向鞋带面积 < 0
        var mirrorH = new double[3, 3]
        {
            { -1.0, 0.0, 300.0 },
            { 0.0, 1.0, 100.0 },
            { 0.0, 0.0, 1.0 }
        };
        var (mTpl, mScn, mFlags) = BuildCorrespondences(mirrorH, 8, templateW, templateH);
        var mirrorRes = OrbFeatureMatchCore.VerifyHomography(
            mirrorH, mTpl, mScn, mFlags,
            templateW, templateH, searchW, searchH, origin,
            ransacThreshold: 5.0, minMatchCount: 4, minInliers: 4, minInlierRatio: 0.25, allowCenterOnlyProjection: false);
        mirrorRes.VerificationPassed.Should().BeFalse();
        mirrorRes.IsQuadrilateralGeometryValid.Should().BeFalse();
        mirrorRes.FailureReason.Should().Be("Projected quadrilateral is invalid.");

        // 3. 奇异秩亏坍缩（全部点坍缩到直线 y' = x' + 50）
        var singularH = new double[3, 3]
        {
            { 1.0, 1.0, 100.0 },
            { 1.0, 1.0, 150.0 },
            { 0.0, 0.0, 1.0 }
        };
        var (sTpl, sScn, sFlags) = BuildCorrespondences(singularH, 8, templateW, templateH);
        var singularRes = OrbFeatureMatchCore.VerifyHomography(
            singularH, sTpl, sScn, sFlags,
            templateW, templateH, searchW, searchH, origin,
            ransacThreshold: 5.0, minMatchCount: 4, minInliers: 4, minInlierRatio: 0.25, allowCenterOnlyProjection: false);
        singularRes.VerificationPassed.Should().BeFalse();
        singularRes.FailureReason.Should().Be("Projected quadrilateral is invalid.");

        // 4. 极端面积膨胀（scale = 3.0 -> AreaRatio = 9.0 > 8.0）
        var hugeScaleH = new double[3, 3]
        {
            { 3.0, 0.0, 50.0 },
            { 0.0, 3.0, 50.0 },
            { 0.0, 0.0, 1.0 }
        };
        var (bTpl, bScn, bFlags) = BuildCorrespondences(hugeScaleH, 8, templateW, templateH);
        var hugeRes = OrbFeatureMatchCore.VerifyHomography(
            hugeScaleH, bTpl, bScn, bFlags,
            templateW, templateH, searchW, searchH, origin,
            ransacThreshold: 5.0, minMatchCount: 4, minInliers: 4, minInlierRatio: 0.25, allowCenterOnlyProjection: false);
        hugeRes.VerificationPassed.Should().BeFalse();
        hugeRes.FailureReason.Should().Be("Projected quadrilateral is invalid.");
    }

    [Fact]
    public void VerifyHomography_DiagnosticFailureReasonsAndCenterOnlyGate_ShouldRemainContractCompatible()
    {
        var identityH = new double[3, 3]
        {
            { 1.0, 0.0, 20.0 },
            { 0.0, 1.0, 20.0 },
            { 0.0, 0.0, 1.0 }
        };
        var origin = new OrbFeatureMatchPoint2D(50.0, 50.0);

        // < 4 对应点
        var threeRes = OrbFeatureMatchCore.CreateInsufficientCorrespondencesResult(3);
        threeRes.FailureReason.Should().Be("At least four point correspondences are required.");
        double.IsFinite(threeRes.MeanReprojectionError).Should().BeTrue();
        double.IsFinite(threeRes.MaxReprojectionError).Should().BeTrue();

        // MatchCount < MinMatchCount
        var (tpl6, scn6, flags6) = BuildCorrespondences(identityH, 6, 100, 100);
        var lowMatches = OrbFeatureMatchCore.VerifyHomography(
            identityH, tpl6, scn6, flags6, 100, 100, 300, 300, origin,
            ransacThreshold: 5.0, minMatchCount: 10, minInliers: 10, minInlierRatio: 0.25, allowCenterOnlyProjection: false);
        lowMatches.VerificationPassed.Should().BeFalse();
        lowMatches.FailureReason.Should().Be("Insufficient feature matches (6 < 10).");

        // InlierRatio 过低
        var partialInliers = new[] { true, true, true, true, false, false, false, false, false, false };
        var (tpl10, scn10, _) = BuildCorrespondences(identityH, 10, 100, 100);
        var lowRatio = OrbFeatureMatchCore.VerifyHomography(
            identityH, tpl10, scn10, partialInliers, 100, 100, 300, 300, origin,
            ransacThreshold: 5.0, minMatchCount: 4, minInliers: 4, minInlierRatio: 0.60, allowCenterOnlyProjection: false);
        lowRatio.VerificationPassed.Should().BeFalse();
        lowRatio.FailureReason.Should().Be("Inlier ratio too low (0.40 < 0.60).");

        // AllowCenterOnlyProjection：四角全出界但中心在界内
        var centerOnlyH = new double[3, 3]
        {
            { 1.2, 0.0, -10.0 },
            { 0.0, 1.2, -10.0 },
            { 0.0, 0.0, 1.0 }
        };
        var (cTpl, cScn, cFlags) = BuildCorrespondences(centerOnlyH, 8, 100, 100);
        var centerOff = OrbFeatureMatchCore.VerifyHomography(
            centerOnlyH, cTpl, cScn, cFlags, 100, 100, 100, 100, origin,
            ransacThreshold: 5.0, minMatchCount: 4, minInliers: 4, minInlierRatio: 0.25, allowCenterOnlyProjection: false);
        centerOff.VerificationPassed.Should().BeFalse();
        centerOff.CornersInsideCount.Should().Be(0);
        centerOff.ProjectedCenterInside.Should().BeTrue();

        var centerOn = OrbFeatureMatchCore.VerifyHomography(
            centerOnlyH, cTpl, cScn, cFlags, 100, 100, 100, 100, origin,
            ransacThreshold: 5.0, minMatchCount: 4, minInliers: 4, minInlierRatio: 0.25, allowCenterOnlyProjection: true);
        centerOn.VerificationPassed.Should().BeTrue(centerOn.FailureReason);
    }

    [Fact]
    public void AffineQuantization_ShouldHandleConstantSubnormalAndExtremeSpansAndRejectNonFinite()
    {
        // 16U 平坦图与正常动态范围
        Span<byte> dst16 = stackalloc byte[4];
        OrbFeatureMatchCore.Quantize16UTo8U([4096, 4096, 4096, 4096], dst16);
        dst16.ToArray().Should().Equal(0, 0, 0, 0);

        OrbFeatureMatchCore.Quantize16UTo8U([1000, 25500, 50000, 1000], dst16);
        dst16[0].Should().Be(0);
        dst16[1].Should().Be(128);
        dst16[2].Should().Be(255);
        dst16[3].Should().Be(0);

        // 32F 次正规极小极差（在 OpenCV convertTo 中 255/range 转 float 会上溢 +Inf 导致 NaN）
        var subnormal32 = new[] { 1.4e-44f, 4.2e-44f, 7.0e-44f };
        var dst32 = new byte[3];
        OrbFeatureMatchCore.TryQuantize32FTo8U(subnormal32, dst32, out var err32).Should().BeTrue(err32);
        dst32[0].Should().Be(0);
        dst32[1].Should().BeInRange(127, 128);
        dst32[2].Should().Be(255);

        // 32F 跨正负最大有限值
        var extreme32 = new[] { -float.MaxValue, 0.0f, float.MaxValue };
        OrbFeatureMatchCore.TryQuantize32FTo8U(extreme32, dst32, out err32).Should().BeTrue(err32);
        dst32.Should().Equal(0, 128, 255);

        // 32F 非有限值拒绝
        OrbFeatureMatchCore.TryQuantize32FTo8U([0.1f, float.NaN, 0.9f], dst32, out var nanErr).Should().BeFalse();
        nanErr.Should().Contain(OrbFeatureMatchCore.FailureCodeNonFiniteInput);
        OrbFeatureMatchCore.TryQuantize32FTo8U([0.1f, float.PositiveInfinity, 0.9f], dst32, out var infErr).Should().BeFalse();
        infErr.Should().Contain(OrbFeatureMatchCore.FailureCodeNonFiniteInput);

        // 64F 次正规极差（255 / 1e-310 在 double 中也会直接上溢 +Infinity！）
        var subnormal64 = new[] { 1.0e-310, 1.5e-310, 2.0e-310 };
        var dst64 = new byte[3];
        OrbFeatureMatchCore.TryQuantize64FTo8U(subnormal64, dst64, out var err64).Should().BeTrue(err64);
        dst64.Should().Equal(0, 128, 255);

        var extreme64 = new[] { -1.0e308, 0.0, 1.0e308 };
        OrbFeatureMatchCore.TryQuantize64FTo8U(extreme64, dst64, out err64).Should().BeTrue(err64);
        dst64.Should().Equal(0, 128, 255);
    }

    [Fact]
    public void ViewportClipping_LiangBarsky16384_ShouldSafelyClipExtremeCoordinatesAndRejectExternalSegments()
    {
        // 横跨 [-16384, 16384] 的超大射影线段 (0, 100) -> (1e7, 100)
        var ok = OrbFeatureMatchCore.TryClipSegmentToSafeViewport(
            new OrbFeatureMatchPoint2D(0.0, 100.0),
            new OrbFeatureMatchPoint2D(1.0e7, 100.0),
            out var seg);

        ok.Should().BeTrue();
        seg.X1.Should().Be(0);
        seg.Y1.Should().Be(100);
        seg.X2.Should().Be(OrbFeatureMatchCore.SafeFixedPointDrawLimit);
        seg.Y2.Should().Be(100);

        // 完全位于安全视口外的线段直接丢弃
        OrbFeatureMatchCore.TryClipSegmentToSafeViewport(
            new OrbFeatureMatchPoint2D(20_000.0, 20_000.0),
            new OrbFeatureMatchPoint2D(50_000.0, 40_000.0),
            out _).Should().BeFalse();

        // 四边形裁剪后所有端点严格处于 [-16384, 16384]
        var extremeQuad = new[]
        {
            new OrbFeatureMatchPoint2D(-1.0e6, -50.0),
            new OrbFeatureMatchPoint2D(1.0e6, -50.0),
            new OrbFeatureMatchPoint2D(1.0e6, 250.0),
            new OrbFeatureMatchPoint2D(-1.0e6, 250.0)
        };
        var clippedQuad = OrbFeatureMatchCore.ClipQuadrilateralForDrawing(extremeQuad);
        clippedQuad.Should().HaveCount(2);
        clippedQuad.Should().OnlyContain(s =>
            Math.Abs(s.X1) <= OrbFeatureMatchCore.SafeFixedPointDrawLimit &&
            Math.Abs(s.Y1) <= OrbFeatureMatchCore.SafeFixedPointDrawLimit &&
            Math.Abs(s.X2) <= OrbFeatureMatchCore.SafeFixedPointDrawLimit &&
            Math.Abs(s.Y2) <= OrbFeatureMatchCore.SafeFixedPointDrawLimit);

        // Marker 含半径边距防越界
        OrbFeatureMatchCore.TryClipMarkerPointToSafeViewport(
            new OrbFeatureMatchPoint2D(16_380.0, 0.0),
            markerSize: 20,
            out _,
            out _).Should().BeFalse();
        OrbFeatureMatchCore.TryClipMarkerPointToSafeViewport(
            new OrbFeatureMatchPoint2D(320.4, 240.6),
            markerSize: 20,
            out var mx,
            out var my).Should().BeTrue();
        mx.Should().Be(320);
        my.Should().Be(241);
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclare28ExactVariantsPerPortWithZeroUnknownAndNoImplicitMinMax()
    {
        var provider = new OrbFeatureMatchImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.OrbFeatureMatch, ["Image", "Template"], OperatorLifecycle.Stable);

        contracts.Select(c => c.InputPort).Should().Equal("Image", "Template");

        foreach (var contract in contracts)
        {
            contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
            contract.SupportedChannels.Should().Equal(1, 3, 4);
            contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
            contract.Variants.Should().HaveCount(28);
            contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);

            var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
            allowed.Should().HaveCount(9);
            allowed.Single(v => v.Depth == "CV_8U" && v.Channels == 1)
                .Verification.Should().Be(ImageContractVerification.VerifiedSupport);
            allowed.Where(v => !(v.Depth == "CV_8U" && v.Channels == 1))
                .Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedConversion);
            allowed.Where(v => v.Depth == "CV_32F")
                .Should().OnlyContain(v =>
                    v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                    v.FailureCode == OrbFeatureMatchCore.FailureCodeNonFiniteInput);

            var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
            rejected.Should().HaveCount(19);
            rejected.Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedRejection);
            rejected.Where(v => v.Channels == 2 && v.Depth is "CV_8U" or "CV_16U" or "CV_32F")
                .Should().OnlyContain(v => v.FailureCode == OrbFeatureMatchCore.FailureCodeChannelsUnsupported);
            rejected.Where(v => v.Depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F")
                .Should().OnlyContain(v => v.FailureCode == OrbFeatureMatchCore.FailureCodeDepthUnsupported);
        }
    }

    [Fact]
    public void SelectTopFeatureIndices_AndTemplateCacheKey_ShouldBeDeterministic()
    {
        float[] responses = [0.5f, 0.9f, 0.9f, 0.9f, 0.2f];
        float[] xs = [10f, 50f, 20f, 20f, 5f];
        float[] ys = [10f, 30f, 30f, 15f, 5f];

        // 0.9f 平局按 Y 升序 -> X 升序 -> 原始索引升序破平局：index 3 (y=15), index 2 (y=30,x=20), index 1 (y=30,x=50)
        var top3 = OrbFeatureMatchCore.SelectTopFeatureIndices(responses, xs, ys, 3);
        top3.Should().Equal(3, 2, 1);

        var bytesA = Encoding.UTF8.GetBytes("template-content-A");
        var bytesB = Encoding.UTF8.GetBytes("template-content-B");
        var key1 = OrbFeatureMatchCore.BuildTemplateCacheKey("meta:1", bytesA, 500, 1.2, 8, 31, 20);
        var key2 = OrbFeatureMatchCore.BuildTemplateCacheKey("meta:1", bytesA, 500, 1.2, 8, 31, 20);
        var keyDiffContent = OrbFeatureMatchCore.BuildTemplateCacheKey("meta:1", bytesB, 500, 1.2, 8, 31, 20);
        var keyDiffFast = OrbFeatureMatchCore.BuildTemplateCacheKey("meta:1", bytesA, 500, 1.2, 8, 31, 16);

        key1.Should().Be(key2);
        key1.Should().NotBe(keyDiffContent);
        key1.Should().NotBe(keyDiffFast);
    }

    private static Parameter CreateRawParam(string name, object? value, string dataType) =>
        new(Guid.NewGuid(), name, name, string.Empty, dataType, value);

    private static Parameter CreateRawJsonParam(string name, string rawValueJson, string dataType)
    {
        var param = new Parameter(Guid.NewGuid(), name, name, string.Empty, dataType, null);
        typeof(Parameter)
            .GetProperty(nameof(Parameter.ValueJson), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(param, rawValueJson);
        return param;
    }

    private static JsonElement ParseJsonElement(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        return doc.RootElement.Clone();
    }

    private static (OrbFeatureMatchPoint2D[] TemplatePoints, OrbFeatureMatchPoint2D[] ScenePoints, bool[] InlierFlags) BuildCorrespondences(
        double[,] homography,
        int count,
        int templateW,
        int templateH)
    {
        var tpl = new OrbFeatureMatchPoint2D[count];
        var scn = new OrbFeatureMatchPoint2D[count];
        var flags = new bool[count];
        for (var i = 0; i < count; i++)
        {
            var tx = 8.0 + ((templateW - 16.0) * ((i % 4) / 3.0));
            var ty = 8.0 + ((templateH - 16.0) * ((i / 4) / Math.Max(1.0, (count / 4.0))));
            tpl[i] = new OrbFeatureMatchPoint2D(tx, ty);
            var w = (homography[2, 0] * tx) + (homography[2, 1] * ty) + homography[2, 2];
            var sx = ((homography[0, 0] * tx) + (homography[0, 1] * ty) + homography[0, 2]) / w;
            var sy = ((homography[1, 0] * tx) + (homography[1, 1] * ty) + homography[1, 2]) / w;
            scn[i] = new OrbFeatureMatchPoint2D(sx, sy);
            flags[i] = true;
        }

        return (tpl, scn, flags);
    }
}
