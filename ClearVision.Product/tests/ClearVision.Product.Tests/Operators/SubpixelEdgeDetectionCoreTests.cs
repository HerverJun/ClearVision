using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class SubpixelEdgeDetectionCoreTests
{
    private readonly SubpixelEdgeDetectionOperator _operator =
        new(Substitute.For<ILogger<SubpixelEdgeDetectionOperator>>());

    [Fact]
    public void OperatorMetadata_ShouldPreserveReferenceGovernanceDeclareDependenciesSingleCnfRulesAnd28Variants()
    {
        var operatorClrType = typeof(SubpixelEdgeDetectionOperator);
        var providerClrType = typeof(SubpixelEdgeDetectionImageContractProvider);

        providerClrType.IsPublic.Should().BeTrue();
        providerClrType.IsSealed.Should().BeTrue();

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("亚像素边缘");
        meta.CategoryId.Should().Be(OperatorCategoryId.FeatureExtraction);
        meta.Lifecycle.Should().Be(OperatorLifecycle.Reference);
        meta.Description.Should().Contain("Non-industrial reference");
        meta.Tags.Should().Contain("non-industrial-reference");
        meta.Tags.Should().NotContain("industrial-remediation");

        var algo = operatorClrType.GetCustomAttribute<AlgorithmInfoAttribute>(inherit: false);
        algo.Should().NotBeNull();
        algo!.KnownLimitations.Should().NotContain(item =>
            item.Contains("BGR2GRAY", StringComparison.OrdinalIgnoreCase) &&
            item.Contains("BGRA", StringComparison.OrdinalIgnoreCase));

        var providerAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(SubpixelEdgeDetectionImageContractProvider));

        var depTypes = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Where(a => a.DependencyType is not null)
            .Select(a => a.DependencyType!)
            .ToArray();
        depTypes.Should().Contain(typeof(SubpixelEdgeDetectionCore));
        depTypes.Should().Contain(typeof(SubpixelEdgeDetectionImageContractProvider));
        depTypes.Should().Contain(typeof(DevernaySubpixelEdgeEngine));
        depTypes.Should().Contain(typeof(StegerSubpixelEdgeDetector));
        depTypes.Should().Contain(typeof(OperatorImageDepthHelper));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));

        // 单参数最多声明 1 条 CNF [OperatorParameterRule]
        var rules = operatorClrType.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray();
        rules.Should().HaveCount(3);
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);

        var edgeThresholdRule = rules.Single(r => r.Parameter == "EdgeThreshold");
        edgeThresholdRule.DisabledWhenAll.Should().Equal("Method!=Steger");
        edgeThresholdRule.HiddenWhenAll.Should().Equal("Method!=Steger");
        edgeThresholdRule.IgnoredWhenAll.Should().Equal("Method!=Steger");

        var lowRule = rules.Single(r => r.Parameter == "LowThreshold");
        lowRule.DisabledWhenAll.Should().Equal("Method==Steger");
        lowRule.HiddenWhenAll.Should().Equal("Method==Steger");
        lowRule.IgnoredWhenAll.Should().Equal("Method==Steger");

        var highRule = rules.Single(r => r.Parameter == "HighThreshold");
        highRule.DisabledWhenAll.Should().Equal("Method==Steger");
        highRule.HiddenWhenAll.Should().Equal("Method==Steger");
        highRule.IgnoredWhenAll.Should().Equal("Method==Steger");

        var metadata = new OperatorFactory().GetMetadata(OperatorType.SubpixelEdgeDetection)!;
        metadata.Category.Should().Be("特征提取");
        metadata.DefaultHidden.Should().BeFalse();

        var contract = metadata.ImageInputContracts.Should().ContainSingle().Subject;
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");

        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(9);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(19);

        foreach (var variant in contract.Variants)
        {
            variant.ConversionPolicy.Should().NotContainEquivalentOf("MinMax");
            variant.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");
        }

        foreach (var twoCh in contract.Variants.Where(v => v.Channels == 2))
        {
            twoCh.Admission.Should().Be(ImageContractAdmission.Rejected);
            twoCh.Verification.Should().Be(ImageContractVerification.VerifiedRejection);
            twoCh.FailureCode.Should().Be(SubpixelEdgeDetectionCore.FailureCodeChannelsUnsupported);
        }

        foreach (var floatAllowed in contract.Variants.Where(v => v.Depth == "CV_32F" && v.Admission == ImageContractAdmission.Allowed))
        {
            floatAllowed.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
            floatAllowed.FailureCode.Should().Be(SubpixelEdgeDetectionCore.FailureCodeNonFiniteInput);
        }
    }

    [Fact]
    public void ParameterConstraintEvaluator_ShouldIsolateParametersAcrossAllFourMethods()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.SubpixelEdgeDetection)!;

        var stegerStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?> { ["Method"] = "Steger" })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

        stegerStates["EdgeThreshold"].EffectiveDisabled.Should().BeFalse();
        stegerStates["EdgeThreshold"].EffectiveVisible.Should().BeTrue();
        stegerStates["EdgeThreshold"].EffectiveIgnored.Should().BeFalse();

        stegerStates["LowThreshold"].EffectiveDisabled.Should().BeTrue();
        stegerStates["LowThreshold"].EffectiveVisible.Should().BeFalse();
        stegerStates["LowThreshold"].EffectiveIgnored.Should().BeTrue();
        stegerStates["HighThreshold"].EffectiveDisabled.Should().BeTrue();
        stegerStates["HighThreshold"].EffectiveVisible.Should().BeFalse();
        stegerStates["HighThreshold"].EffectiveIgnored.Should().BeTrue();

        foreach (var nonSteger in new[] { "Devernay", "GradientInterp", "GaussianFit" })
        {
            var states = OperatorParameterConstraintEvaluator
                .ResolveStates(metadata, new Dictionary<string, object?> { ["Method"] = nonSteger })
                .ToDictionary(s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

            states["EdgeThreshold"].EffectiveDisabled.Should().BeTrue(nonSteger);
            states["EdgeThreshold"].EffectiveVisible.Should().BeFalse(nonSteger);
            states["EdgeThreshold"].EffectiveIgnored.Should().BeTrue(nonSteger);

            states["LowThreshold"].EffectiveDisabled.Should().BeFalse(nonSteger);
            states["LowThreshold"].EffectiveVisible.Should().BeTrue(nonSteger);
            states["LowThreshold"].EffectiveIgnored.Should().BeFalse(nonSteger);
            states["HighThreshold"].EffectiveDisabled.Should().BeFalse(nonSteger);
            states["HighThreshold"].EffectiveVisible.Should().BeTrue(nonSteger);
            states["HighThreshold"].EffectiveIgnored.Should().BeFalse(nonSteger);
        }
    }

    [Theory]
    [InlineData("Devernay", (int)SubpixelEdgeDetectionMethod.Devernay, "Devernay")]
    [InlineData("devernay", (int)SubpixelEdgeDetectionMethod.Devernay, "Devernay")]
    [InlineData("  DEVERNAY|Devernay连续高斯导数亚像素  ", (int)SubpixelEdgeDetectionMethod.Devernay, "Devernay")]
    [InlineData("Steger", (int)SubpixelEdgeDetectionMethod.Steger, "Steger")]
    [InlineData("steger|Steger海森特征脊线亚像素", (int)SubpixelEdgeDetectionMethod.Steger, "Steger")]
    [InlineData("GradientInterp", (int)SubpixelEdgeDetectionMethod.GradientInterp, "GradientInterp")]
    [InlineData("gradientinterp|GradientInterp法向梯度抛物线插值", (int)SubpixelEdgeDetectionMethod.GradientInterp, "GradientInterp")]
    [InlineData("GaussianFit", (int)SubpixelEdgeDetectionMethod.GaussianFit, "GaussianFit")]
    [InlineData("GAUSSIANFIT|GaussianFit法向对数高斯三点拟合", (int)SubpixelEdgeDetectionMethod.GaussianFit, "GaussianFit")]
    public void TryResolveParameters_ShouldNormalizeCaseAndOptionLabelFormat(
        string rawMethod,
        int expectedMethodOrdinal,
        string expectedCanonical)
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = rawMethod,
            ["Sigma"] = "1.5"
        });

        SubpixelEdgeDetectionCore.TryResolveParameters(op, out var settings, out var error).Should().BeTrue(error);
        settings.Method.Should().Be((SubpixelEdgeDetectionMethod)expectedMethodOrdinal);
        settings.CanonicalMethodName.Should().Be(expectedCanonical);
        settings.Sigma.Should().BeApproximately(1.5, 1e-12);
    }

    [Fact]
    public void ValidateParameters_ShouldRejectUnknownNumericBooleanOrMalformedMethods()
    {
        using var jsonDoc = JsonDocument.Parse("{\"num\":1,\"flag\":true,\"empty\":\"   \"}");
        var badMethodPayloads = new object?[]
        {
            "",
            "   ",
            "Canny",
            "Zernike",
            "0",
            "1",
            "true",
            "false",
            "|Steger",
            "Steger|",
            "Steger|desc|extra",
            0,
            2,
            1.5,
            true,
            false,
            jsonDoc.RootElement.GetProperty("num"),
            jsonDoc.RootElement.GetProperty("flag"),
            jsonDoc.RootElement.GetProperty("empty")
        };

        foreach (var bad in badMethodPayloads)
        {
            var op = CreateOperator(new Dictionary<string, object?> { ["Method"] = bad });
            var validation = _operator.ValidateParameters(op);
            validation.IsValid.Should().BeFalse($"Method payload '{bad}' must fail closed.");
        }
    }

    [Fact]
    public void ValidateParameters_ShouldPhysicallyIsolateHiddenDirtyParametersInBothDirections()
    {
        // 1. Steger 模式：彻底忽略非法的 LowThreshold / HighThreshold（含倒挂、负数、NaN、乱码、bool），且锁定固定默认 (50, 150)
        var stegerWithDirtyHysteresis = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = "steger|Steger海森特征脊线亚像素",
            ["Sigma"] = 1.8,
            ["EdgeThreshold"] = 12.5,
            ["LowThreshold"] = 240.0,
            ["HighThreshold"] = 10.0
        });
        _operator.ValidateParameters(stegerWithDirtyHysteresis).IsValid.Should().BeTrue();
        SubpixelEdgeDetectionCore.TryResolveParameters(stegerWithDirtyHysteresis, out var stegerSettings, out _)
            .Should().BeTrue();
        stegerSettings.CanonicalMethodName.Should().Be("Steger");
        stegerSettings.EffectiveLowThreshold.Should().Be(SubpixelEdgeDetectionCore.StegerFixedCannyLowThreshold);
        stegerSettings.EffectiveHighThreshold.Should().Be(SubpixelEdgeDetectionCore.StegerFixedCannyHighThreshold);
        stegerSettings.EffectiveEdgeThreshold.Should().BeApproximately(12.5, 1e-12);

        var stegerWithGarbageHysteresis = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = "Steger",
            ["LowThreshold"] = "corrupted-nan",
            ["HighThreshold"] = true,
            ["EdgeThreshold"] = 0.0
        });
        _operator.ValidateParameters(stegerWithGarbageHysteresis).IsValid.Should().BeTrue();

        // Steger 模式下非法 EdgeThreshold 必须严格拦截
        foreach (var badEdge in new object?[] { -0.01, 1000.01, "NaN", "Infinity", "-Infinity", "1,000", "abc", true })
        {
            var badSteger = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = "Steger",
                ["EdgeThreshold"] = badEdge
            });
            _operator.ValidateParameters(badSteger).IsValid.Should().BeFalse();
        }

        // 2. Devernay / GradientInterp / GaussianFit 模式：彻底忽略隐藏态脏 EdgeThreshold，但严格拦截非法 Low/HighThreshold
        foreach (var method in new[] { "Devernay", "GradientInterp", "GaussianFit" })
        {
            var withDirtyEdgeThreshold = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = method,
                ["LowThreshold"] = 25.0,
                ["HighThreshold"] = 85.0,
                ["Sigma"] = 1.2,
                ["EdgeThreshold"] = "corrupted-hidden-value"
            });
            _operator.ValidateParameters(withDirtyEdgeThreshold).IsValid.Should().BeTrue(method);

            var withNegativeNanEdgeThreshold = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = method,
                ["LowThreshold"] = 0.0,
                ["HighThreshold"] = 255.0,
                ["EdgeThreshold"] = "NaN"
            });
            _operator.ValidateParameters(withNegativeNanEdgeThreshold).IsValid.Should().BeTrue(method);

            // LowThreshold >= HighThreshold（相等与倒挂）均严格失败关闭
            var equalThresholds = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = method,
                ["LowThreshold"] = 80.0,
                ["HighThreshold"] = 80.0
            });
            _operator.ValidateParameters(equalThresholds).IsValid.Should().BeFalse(method);

            var invertedThresholds = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = method,
                ["LowThreshold"] = 120.0,
                ["HighThreshold"] = 80.0
            });
            _operator.ValidateParameters(invertedThresholds).IsValid.Should().BeFalse(method);

            foreach (var badThresh in new object?[] { -0.1, 255.1, "NaN", "-Infinity", "1,00", true })
            {
                var badLow = CreateOperator(new Dictionary<string, object?>
                {
                    ["Method"] = method,
                    ["LowThreshold"] = badThresh,
                    ["HighThreshold"] = 200.0
                });
                _operator.ValidateParameters(badLow).IsValid.Should().BeFalse(method);
            }
        }
    }

    [Fact]
    public void ValidateParameters_ShouldEnforceStrictSigmaInvariantCultureAndRejectDuplicateParameters()
    {
        using var jsonDoc = JsonDocument.Parse("{\"sigmaNum\":2.5,\"sigmaStr\":\"0.1\",\"thousand\":\"1,5\"}");

        var validBoundary = CreateOperator(new Dictionary<string, object?>
        {
            ["Sigma"] = jsonDoc.RootElement.GetProperty("sigmaStr")
        });
        _operator.ValidateParameters(validBoundary).IsValid.Should().BeTrue();

        var validMax = CreateOperator(new Dictionary<string, object?>
        {
            ["Sigma"] = 10.0m
        });
        _operator.ValidateParameters(validMax).IsValid.Should().BeTrue();

        foreach (var rawNonFinite in new object?[]
                 {
                     double.NaN,
                     double.PositiveInfinity,
                     double.NegativeInfinity,
                     float.NaN,
                     float.PositiveInfinity,
                     float.NegativeInfinity,
                     true,
                     false,
                     "1,000"
                 })
        {
            SubpixelEdgeDetectionCore.TryConvertStrictDouble(rawNonFinite, out _).Should().BeFalse();
        }

        foreach (var badSigma in new object?[]
                 {
                     0.0999,
                     10.0001,
                     "NaN",
                     "Infinity",
                     "-Infinity",
                     true,
                     false,
                     "",
                     "1,5",
                     jsonDoc.RootElement.GetProperty("thousand")
                 })
        {
            var badOp = CreateOperator(new Dictionary<string, object?> { ["Sigma"] = badSigma });
            _operator.ValidateParameters(badOp).IsValid.Should().BeFalse();
        }

        // 大小写冲突的重复参数必须严格拒绝
        var duplicateOp = new Operator("Dup", OperatorType.SubpixelEdgeDetection, 0, 0);
        duplicateOp.AddParameter(new Parameter(Guid.NewGuid(), "Sigma", "Sigma", string.Empty, "double", 1.0));
        duplicateOp.AddParameter(new Parameter(Guid.NewGuid(), "sigma", "sigma", string.Empty, "double", 2.0));
        _operator.ValidateParameters(duplicateOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryValidateImageLayoutAndContinuousDomain_ShouldMatchAll28ContractVariants()
    {
        var provider = new SubpixelEdgeDetectionImageContractProvider();
        var contract = provider.GetContracts(OperatorType.SubpixelEdgeDetection, ["Image"], OperatorLifecycle.Reference)
            .Single();

        foreach (var variant in contract.Variants)
        {
            var ok = SubpixelEdgeDetectionCore.TryValidateImageLayout(
                variant.Depth,
                variant.Channels,
                hasNonFiniteFloatValues: false,
                out var code,
                out _);

            if (variant.Admission == ImageContractAdmission.Allowed)
            {
                ok.Should().BeTrue($"{variant.Depth}C{variant.Channels}");
            }
            else
            {
                ok.Should().BeFalse($"{variant.Depth}C{variant.Channels}");
                code.Should().Be(variant.FailureCode);
            }
        }

        SubpixelEdgeDetectionCore.TryValidateImageLayout("CV_32F", 3, hasNonFiniteFloatValues: true, out var nonFiniteCode, out _)
            .Should().BeFalse();
        nonFiniteCode.Should().Be(SubpixelEdgeDetectionCore.FailureCodeNonFiniteInput);

        SubpixelEdgeDetectionCore.TryPlanContinuousIntensityDomain("CV_8U", 10.0, 220.0, out var plan8u, out _).Should().BeTrue();
        plan8u.ScaleToContinuousByteDomain.Should().Be(1.0);

        SubpixelEdgeDetectionCore.TryPlanContinuousIntensityDomain("CV_16U", 1000.0, 60000.0, out var plan16u, out _).Should().BeTrue();
        plan16u.ScaleToContinuousByteDomain.Should().BeApproximately(255.0 / ushort.MaxValue, 1e-15);

        SubpixelEdgeDetectionCore.TryPlanContinuousIntensityDomain("CV_32F", 0.1, 0.9, out var plan32fUnit, out _).Should().BeTrue();
        plan32fUnit.ScaleToContinuousByteDomain.Should().Be(255.0);

        SubpixelEdgeDetectionCore.TryPlanContinuousIntensityDomain("CV_32F", -20.0, 380.0, out var plan32fWide, out _).Should().BeTrue();
        plan32fWide.OffsetBeforeScale.Should().BeApproximately(-20.0, 1e-12);
        plan32fWide.ScaleToContinuousByteDomain.Should().BeApproximately(255.0 / 400.0, 1e-12);

        SubpixelEdgeDetectionCore.TryPlanContinuousIntensityDomain("CV_16U", 500.0, 500.0, out var constantPlan, out _).Should().BeTrue();
        constantPlan.IsConstant.Should().BeTrue();

        SubpixelEdgeDetectionCore.TryPlanContinuousIntensityDomain("CV_32F", double.NaN, 1.0, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void SubpixelOffsetsAndTraditionalCandidateRefinement_ShouldRecoverExactAnalyticalPeaks()
    {
        // 1. 抛物线解析峰值恢复：M(t) = 120 - 35 * (t - delta)^2
        const double trueParabolicDelta = 0.28;
        static double ParabolicProfile(double t) => 120.0 - (35.0 * (t - trueParabolicDelta) * (t - trueParabolicDelta));

        SubpixelEdgeDetectionCore.TryComputeParabolicOffset(
                ParabolicProfile(-1.0),
                ParabolicProfile(0.0),
                ParabolicProfile(1.0),
                out var parabolicOffset)
            .Should().BeTrue();
        parabolicOffset.Should().BeApproximately(trueParabolicDelta, 1e-12);

        // 2. 高斯包络对数三点拟合零偏差恢复：M(t) = 180 * exp(-(t - delta)^2 / (2 * 1.15^2))
        const double trueGaussianDelta = -0.34;
        const double gaussianSigma = 1.15;
        static double GaussianProfile(double t) =>
            180.0 * Math.Exp(-((t - trueGaussianDelta) * (t - trueGaussianDelta)) / (2.0 * gaussianSigma * gaussianSigma));

        SubpixelEdgeDetectionCore.TryComputeGaussianFitOffset(
                GaussianProfile(-1.0),
                GaussianProfile(0.0),
                GaussianProfile(1.0),
                out var gaussianOffset)
            .Should().BeTrue();
        gaussianOffset.Should().BeApproximately(trueGaussianDelta, 1e-12);

        // 3. 候选去重、边界排除、零梯度剔除与斜向法线投射
        const int width = 8;
        const int height = 8;
        var sobelX = new double[width * height];
        var sobelY = new double[width * height];

        // (3, 4) 处梯度为 (60, 80) -> |G|=100, 法向 (0.6, 0.8)
        sobelX[(4 * width) + 3] = 60.0;
        sobelY[(4 * width) + 3] = 80.0;
        // 边界点 (0, 4) 即使有强梯度也必须排除
        sobelX[(4 * width) + 0] = 200.0;

        var contours = new IReadOnlyList<(int X, int Y)>[]
        {
            new[] { (0, 4), (3, 4), (3, 4), (2, 2) }, // (3,4) 重复，(2,2) 零梯度
            new[] { (3, 4) } // 跨轮廓重复
        };

        var candidates = SubpixelEdgeDetectionCore.BuildUniqueCandidatesFromPlanes(contours, width, height, sobelX, sobelY);
        candidates.Should().ContainSingle();
        candidates[0].X.Should().Be(3);
        candidates[0].Y.Should().Be(4);
        candidates[0].DxNorm.Should().BeApproximately(0.6, 1e-12);
        candidates[0].DyNorm.Should().BeApproximately(0.8, 1e-12);
        candidates[0].Strength.Should().BeApproximately(100.0, 1e-12);

        // 令 m(-1)=80, m(0)=100, m(+1)=90 -> offset = 0.5 * (80 - 90) / (80 - 200 + 90) = -5 / -30 = +1/6
        var refined = SubpixelEdgeDetectionCore.RefineTraditionalCandidates(
            candidates,
            mMinusValues: [80.0],
            mPlusValues: [90.0],
            useGaussianFit: false);

        refined.Should().ContainSingle();
        refined[0].X.Should().BeApproximately(3.0 + (0.6 / 6.0), 1e-12);
        refined[0].Y.Should().BeApproximately(4.0 + (0.8 / 6.0), 1e-12);
    }

    [Fact]
    public void StegerManagedKernelsAndHessianSolver_ShouldLocalizeSubpixelEdgeAndRespectCancellation()
    {
        var (smooth, first, second, radius) = SubpixelEdgeDetectionCore.CreateStegerGaussianKernels(1.2);
        radius.Should().Be(4);
        smooth.Sum().Should().BeApproximately(1.0, 1e-12);
        first.Sum().Should().BeApproximately(0.0, 1e-12);
        second.Sum().Should().BeApproximately(0.0, 1e-12);

        SubpixelEdgeDetectionCore.TryComputeStegerHessianPoint(
                x: 40,
                y: 20,
                gx: 40.0,
                gy: 0.0,
                gxx: -80.0,
                gyy: -5.0,
                gxy: 0.0,
                edgeThreshold: 0.1,
                maxOffset: 0.5,
                out var pt)
            .Should().BeTrue();
        pt.X.Should().BeApproximately(40.5, 1e-9);
        pt.Y.Should().BeApproximately(20.0, 1e-9);
        Math.Abs(pt.NormalX).Should().BeApproximately(1.0, 1e-9);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var mask = new byte[16 * 16];
        var plane = new double[16 * 16];
        var act = () => SubpixelEdgeDetectionCore.EvaluateStegerCandidates(
            mask, 16, 16, 2, plane, plane, plane, plane, plane, 5.0, cancellationToken: cts.Token);
        act.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void BuildAdditionalOutputDataAndOverlayPlan_ShouldDiscloseReferenceModelAndClipExtremeCoordinatesSafely()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = "devernay|Devernay连续高斯导数亚像素",
            ["Sigma"] = 1.4,
            ["LowThreshold"] = 25.0,
            ["HighThreshold"] = 75.0
        });
        SubpixelEdgeDetectionCore.TryResolveParameters(op, out var settings, out _).Should().BeTrue();

        var points = new List<SubpixelEdgeDetectionPointData>
        {
            new(12.3, 18.7, 1.0, 0.0, 145.0),
            new(62.2, 30.0, 1.0, 0.0, 110.0),          // 法向终点 67.2 越出 64px 宽画布右边界，应被裁剪至 x=63
            new(1.0e9, -1.0e9, 0.6, 0.8, 200.0),       // 超大坐标完全在视口外，不得产生溢出线段或圆点
            new(double.NaN, 10.0, 1.0, 0.0, 50.0)      // 非有限点安全跳过
        };

        var outputData = SubpixelEdgeDetectionCore.BuildAdditionalOutputData(points, contourCount: 2, in settings);
        outputData["Method"].Should().Be("Devernay");
        outputData["EdgeCount"].Should().Be(4);
        outputData["ContourCount"].Should().Be(2);
        Convert.ToDouble(outputData["SigmaUsed"]).Should().BeApproximately(1.4, 1e-12);
        outputData["AlgorithmClass"].Should().Be("DevernayGaussianSubpixel");
        outputData["CapabilityLevel"].Should().Be("NonIndustrialReference");
        outputData["IndustrialGradeModel"].Should().Be(false);
        outputData["NotIndustrialMetrologyModel"].Should().Be(true);
        outputData["RequiresApplicationValidation"].Should().Be(true);
        ((string[])outputData["Diagnostics"]).Should().NotBeEmpty();

        var plan = SubpixelEdgeDetectionCore.BuildOverlayPlan(64, 48, points, settings.CanonicalMethodName);
        plan.TitleText.Should().Be("Devernay: 4 edges");
        plan.TitleAnchor.Should().Be((10, 30));
        plan.EdgeDots.Should().HaveCount(2);
        plan.NormalSegments.Should().HaveCount(2);
        plan.NormalSegments[1].StartX.Should().Be(62);
        plan.NormalSegments[1].EndX.Should().Be(63);

        // 跨越 [-16384, 16384] 的超长线段 Liang-Barsky 裁剪验证
        var fullSafeViewport = new SubpixelEdgeDetectionViewport(-20_000, -20_000, 20_000, 20_000);
        SubpixelEdgeDetectionCore.TryClipSegmentLiangBarsky(
                -100_000.0,
                -50_000.0,
                100_000.0,
                50_000.0,
                fullSafeViewport,
                out var clipped)
            .Should().BeTrue();
        clipped.StartX.Should().BeGreaterOrEqualTo(-SubpixelEdgeDetectionCore.SafeFixedPointDrawLimit);
        clipped.EndX.Should().BeLessOrEqualTo(SubpixelEdgeDetectionCore.SafeFixedPointDrawLimit);
        clipped.StartY.Should().BeGreaterOrEqualTo(-SubpixelEdgeDetectionCore.SafeFixedPointDrawLimit);
        clipped.EndY.Should().BeLessOrEqualTo(SubpixelEdgeDetectionCore.SafeFixedPointDrawLimit);
    }

    private static Operator CreateOperator(IReadOnlyDictionary<string, object?> parameters)
    {
        var op = new Operator("SubpixelCoreTest", OperatorType.SubpixelEdgeDetection, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value!));
        }

        return op;
    }

    [Fact]
    public void CreateStegerGaussianKernels_SmallSigma_ShouldPreserveUnitFirstMomentAndAvoidCollapse()
    {
        var (_, first, second, radius) = SubpixelEdgeDetectionCore.CreateStegerGaussianKernels(0.2);
        double firstMoment = 0.0;
        double secondMoment = 0.0;
        for (var i = -radius; i <= radius; i++)
        {
            firstMoment += i * first[i + radius];
            secondMoment += 0.5 * i * i * second[i + radius];
        }

        firstMoment.Should().BeApproximately(1.0, 1e-6);
        secondMoment.Should().BeApproximately(1.0, 1e-6);
    }

    [Fact]
    public void StegerFitLine_VerticalAndDiagonalLines_ShouldProduceAccurateUnitNormal()
    {
        var detector = new ClearVision.Product.Infrastructure.ImageProcessing.StegerSubpixelEdgeDetector();
        var verticalPoints = new List<ClearVision.Product.Infrastructure.ImageProcessing.SubpixelEdgePoint>
        {
            new() { X = 50.0, Y = 10.0, NormalX = 1.0, NormalY = 0.0, Strength = 100.0 },
            new() { X = 50.0, Y = 20.0, NormalX = 1.0, NormalY = 0.0, Strength = 100.0 },
            new() { X = 50.0, Y = 30.0, NormalX = 1.0, NormalY = 0.0, Strength = 100.0 }
        };

        var (va, vb, _, vRmse) = detector.FitLine(verticalPoints);
        Math.Abs(va).Should().BeApproximately(1.0, 1e-6);
        Math.Abs(vb).Should().BeApproximately(0.0, 1e-6);
        vRmse.Should().BeApproximately(0.0, 1e-6);

        var diagonalPoints = new List<ClearVision.Product.Infrastructure.ImageProcessing.SubpixelEdgePoint>
        {
            new() { X = 10.0, Y = 20.0, NormalX = 1.0, NormalY = 0.0, Strength = 100.0 },
            new() { X = 20.0, Y = 40.0, NormalX = 1.0, NormalY = 0.0, Strength = 100.0 },
            new() { X = 30.0, Y = 60.0, NormalX = 1.0, NormalY = 0.0, Strength = 100.0 }
        };

        var (da, db, _, dRmse) = detector.FitLine(diagonalPoints);
        dRmse.Should().BeApproximately(0.0, 1e-6);
        Math.Abs((da * 1.0) + (db * 2.0)).Should().BeLessThan(1e-6);
    }

    [Fact]
    public void TryComputeParabolicAndGaussianOffset_NonLocalMaximum_ShouldReturnFalse()
    {
        SubpixelEdgeDetectionCore.TryComputeParabolicOffset(100.0, 80.0, 90.0, out _).Should().BeFalse();
        SubpixelEdgeDetectionCore.TryComputeGaussianFitOffset(100.0, 80.0, 90.0, out _).Should().BeFalse();
    }
}
