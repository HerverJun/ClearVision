using System.Globalization;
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

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class FrameChangeTriggerCoreTests : IDisposable
{
    private readonly IDisposable _authorityScope = TestExecutionAuthorityScope.Enter();

    public void Dispose() => _authorityScope.Dispose();

    [Fact]
    public void OperatorMetadata_ShouldDeclareDependenciesSingleCnfRulesAnd28VariantContractWithoutUnknownOrMinMax()
    {
        var operatorClrType = typeof(FrameChangeTriggerOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.0.1");
        meta.CategoryId.Should().Be(OperatorCategoryId.FlowControl);

        var providerAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(FrameChangeTriggerImageContractProvider));

        var dependencyAttrs = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .ToArray();
        dependencyAttrs.Select(attr => attr.DependencyType).Should().Contain(
        [
            typeof(FrameChangeTriggerCore),
            typeof(FrameChangeTriggerCoreEngine),
            typeof(FrameChangeTriggerCoreStateStore),
            typeof(FrameChangeTriggerImageContractProvider),
            typeof(FrameChangeTriggerKernel),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);
        dependencyAttrs.Select(attr => attr.SourcePath)
            .Should().Contain("ClearVision.Product/src/ClearVision.Product.Core/Services/ExecutionAuthorityContext.cs");

        var paramRules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        paramRules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);

        var alphaRule = paramRules.Single(r => r.Parameter == "ReferenceUpdateAlpha");
        alphaRule.DisabledWhenAny.Should().BeEquivalentTo("Enabled==false", "ReferenceUpdateMode!=ExponentialMovingAverage");

        var resetRule = paramRules.Single(r => r.Parameter == "ResetAfterNoChangeFrames");
        resetRule.DisabledWhenAny.Should().BeEquivalentTo("Enabled==false", "TriggerOnRisingEdgeOnly==false");

        var contracts = OperatorImageContractResolver.Resolve(
            typeof(FrameChangeTriggerOperator),
            OperatorType.FrameChangeTrigger);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.InputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.OutputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");

        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().OnlyContain(v =>
            v.Mode == "Default" &&
            v.Admission != ImageContractAdmission.Unknown &&
            v.Verification != ImageContractVerification.Unknown &&
            !v.Condition.Contains("MinMax", StringComparison.OrdinalIgnoreCase) &&
            !v.ConversionPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase) &&
            !v.OutputDepthPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase) &&
            !v.DynamicRangePolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase));

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Where(v => v.Depth == "CV_32F").Should().OnlyContain(v =>
            v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
            v.FailureCode == FrameChangeTriggerCore.FailureCodeNonFiniteInput);

        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        rejected.Should().HaveCount(19);
        rejected.Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedRejection);
    }

    [Fact]
    public void TryResolveParameters_ShouldEnforceInvariantCultureDuplicatesKernelParityProfilesAndIsolation()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            // Profiles
            var noiseGuardOp = CreateOperator(("Profile", "line_noise_guard"));
            FrameChangeTriggerCore.TryResolveParameters(noiseGuardOp, out var noiseGuard, out var err).Should().BeTrue(err);
            noiseGuard.BlurSize.Should().Be(3);
            noiseGuard.MorphOpenSize.Should().Be(3);
            noiseGuard.NormalizeMode.Should().Be(FrameChangeTriggerCoreNormalizeMode.MeanShift);
            noiseGuard.ReferenceUpdateMode.Should().Be(FrameChangeTriggerCoreReferenceMode.StableBackground);
            noiseGuard.MinConsecutiveChangedFrames.Should().Be(2);
            noiseGuard.ResetAfterNoChangeFrames.Should().Be(2);

            var lowContrastOp = CreateOperator(("Profile", "line_low_contrast"));
            FrameChangeTriggerCore.TryResolveParameters(lowContrastOp, out var lowContrast, out err).Should().BeTrue(err);
            lowContrast.PixelThreshold.Should().Be(12);
            lowContrast.MinChangeRatio.Should().Be(0.012);
            lowContrast.AdaptivePixelThreshold.Should().BeTrue();
            lowContrast.ReferenceUpdateMode.Should().Be(FrameChangeTriggerCoreReferenceMode.ExponentialMovingAverage);
            lowContrast.ReferenceUpdateAlpha.Should().Be(0.03);

            // Unknown profile fails closed
            FrameChangeTriggerCore.TryResolveParameters(CreateOperator(("Profile", "unknown_profile")), out _, out err)
                .Should().BeFalse();
            err.Should().Contain("Profile");

            // Duplicate parameter names fail closed
            var dupOp = CreateOperator(("PixelThreshold", 20), ("pixelthreshold", 30));
            FrameChangeTriggerCore.TryResolveParameters(dupOp, out _, out err).Should().BeFalse();
            err.Should().Contain("duplicate parameter");

            // Strict numeric / culture / boolean / non-finite rejections
            foreach (var invalid in new object[] { true, false, "1,000", "2.5", "NaN", "Infinity", JsonDocument.Parse("true").RootElement })
            {
                FrameChangeTriggerCore.TryResolveParameters(CreateOperator(("PixelThreshold", invalid)), out _, out _)
                    .Should().BeFalse($"PixelThreshold={invalid} must fail closed");
            }

            foreach (var invalidRatio in new object[] { true, "0,5", "NaN", "Infinity", "-Infinity", -0.01, 1.01 })
            {
                FrameChangeTriggerCore.TryResolveParameters(CreateOperator(("MinChangeRatio", invalidRatio)), out _, out _)
                    .Should().BeFalse($"MinChangeRatio={invalidRatio} must fail closed");
            }

            // Boxed non-finite float/double directly against strict converters
            foreach (object rawNonFinite in new object[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                FrameChangeTriggerCore.TryConvertStrictInt(rawNonFinite, out _).Should().BeFalse();
                FrameChangeTriggerCore.TryConvertStrictDouble(rawNonFinite, out _).Should().BeFalse();
            }

            // BlurSize and MorphOpenSize odd kernel bounds
            foreach (var validKernel in new[] { 0, 3, 5, 7, 9, 11, 13, 15 })
            {
                FrameChangeTriggerCore.TryResolveParameters(
                        CreateOperator(("BlurSize", validKernel), ("MorphOpenSize", validKernel)),
                        out var parsed,
                        out err)
                    .Should().BeTrue(err);
                parsed.BlurSize.Should().Be(validKernel);
                parsed.MorphOpenSize.Should().Be(validKernel);
            }

            foreach (var invalidKernel in new[] { -1, 1, 2, 4, 16, 17 })
            {
                FrameChangeTriggerCore.TryResolveParameters(CreateOperator(("BlurSize", invalidKernel)), out _, out _)
                    .Should().BeFalse($"BlurSize={invalidKernel} must fail closed");
                FrameChangeTriggerCore.TryResolveParameters(CreateOperator(("MorphOpenSize", invalidKernel)), out _, out _)
                    .Should().BeFalse($"MorphOpenSize={invalidKernel} must fail closed");
            }

            // Inactive parameter physical isolation
            var isolatedOp = CreateOperator(
                ("ReferenceUpdateMode", "PreviousFrame"),
                ("ReferenceUpdateAlpha", 0.9),
                ("TriggerOnRisingEdgeOnly", false),
                ("ResetAfterNoChangeFrames", 7));
            FrameChangeTriggerCore.TryResolveParameters(isolatedOp, out var isolated, out err).Should().BeTrue(err);
            isolated.ReferenceUpdateAlpha.Should().Be(FrameChangeTriggerParsedParameters.LineFastDefault.ReferenceUpdateAlpha);
            isolated.ResetAfterNoChangeFrames.Should().Be(0);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void TryResolveRoiStrict_ShouldRejectOutOfBoundsAndNegative_WhileClampedPreservesEdgeClamp()
    {
        FrameChangeTriggerCoreEngine.TryResolveRoiStrict(0, 0, 0, 0, 16, 16, out var fullRoi, out var err)
            .Should().BeTrue(err);
        fullRoi.Should().Be(new FrameChangeTriggerRoiRect(0, 0, 16, 16));

        FrameChangeTriggerCoreEngine.TryResolveRoiStrict(99, 99, 50, 50, 16, 16, out _, out err)
            .Should().BeFalse();
        err.Should().Contain("outside image bounds");

        FrameChangeTriggerCoreEngine.TryResolveRoiStrict(10, 10, 10, 10, 16, 16, out _, out err)
            .Should().BeFalse();
        err.Should().Contain("exceeds image bounds");

        FrameChangeTriggerCoreEngine.TryResolveRoiStrict(-1, 0, 5, 5, 16, 16, out _, out _)
            .Should().BeFalse();
        FrameChangeTriggerCoreEngine.TryResolveRoiStrict(0, 0, -5, 5, 16, 16, out _, out _)
            .Should().BeFalse();

        var clamped = FrameChangeTriggerCoreEngine.ResolveRoiClamped(99, 99, 50, 50, 16, 16);
        clamped.Should().Be(new FrameChangeTriggerRoiRect(15, 15, 1, 1));
    }

    [Fact]
    public void CoreEngine_ShouldSupportNormalizationAdaptiveThresholdReferenceModesAndMonotonicCooldown()
    {
        // MeanShift normalization cancels global lighting shift
        var bg = Enumerable.Repeat((byte)80, 64).ToArray();
        var drifted = Enumerable.Repeat((byte)130, 64).ToArray();
        var shifted = FrameChangeTriggerCoreEngine.ApplyMeanShift(bg, drifted);
        shifted.Should().OnlyContain(v => v == 80);

        // PercentileClip on constant image does not divide by zero
        var clipped = FrameChangeTriggerCoreEngine.ApplyPercentileClip(bg);
        clipped.Should().HaveCount(64);

        // Adaptive pixel threshold clamps inside [1, 255]
        var diff = Enumerable.Repeat((byte)4, 64).ToArray();
        var adaptiveThreshold = FrameChangeTriggerCoreEngine.ResolveEffectivePixelThreshold(
            diff,
            FrameChangeTriggerParsedParameters.LineLowContrast);
        adaptiveThreshold.Should().BeInRange(1, 12);

        // Consecutive frames + rising edge + reset + monotonic cooldown (including backward clock jump safety)
        var parameters = FrameChangeTriggerParsedParameters.LineFastDefault with
        {
            PixelThreshold = 20,
            MinChangeRatio = 0.25,
            MinChangePixels = 10,
            CooldownMs = 500,
            MinConsecutiveChangedFrames = 2,
            ResetAfterNoChangeFrames = 1,
            TriggerOnRisingEdgeOnly = true,
            ReferenceUpdateMode = FrameChangeTriggerCoreReferenceMode.StableBackground
        };

        var state = new FrameChangeTriggerStateSnapshot();
        var arrival = Enumerable.Repeat((byte)220, 64).ToArray();

        var baseline = FrameChangeTriggerCoreEngine.Evaluate(state, bg, 8, 8, "CV_8U", 1, parameters, monotonicNowMs: 1000);
        baseline.Triggered.Should().BeFalse();
        baseline.Reason.Should().Be("baseline");

        var warmup = FrameChangeTriggerCoreEngine.Evaluate(state, arrival, 8, 8, "CV_8U", 1, parameters, monotonicNowMs: 1100);
        warmup.Triggered.Should().BeFalse();
        warmup.Reason.Should().Be("consecutive_warmup");

        var triggered = FrameChangeTriggerCoreEngine.Evaluate(state, arrival, 8, 8, "CV_8U", 1, parameters, monotonicNowMs: 1200);
        triggered.Triggered.Should().BeTrue();
        triggered.Reason.Should().Be("change_detected");
        triggered.CooldownRemainingMs.Should().Be(500);

        // Backward injected monotonic timestamp stays conservatively clamped at <= cooldownMs
        var backwardCooldown = FrameChangeTriggerCoreEngine.GetCooldownRemainingMs(state, 500, monotonicNowMs: 900);
        backwardCooldown.Should().Be(500);

        // Within cooldown window
        var cooldown = FrameChangeTriggerCoreEngine.Evaluate(state, arrival, 8, 8, "CV_8U", 1, parameters, monotonicNowMs: 1400);
        cooldown.Triggered.Should().BeFalse();
        cooldown.Reason.Should().Be("cooldown");
        cooldown.CooldownRemainingMs.Should().Be(300);

        // After cooldown, sustained change suppressed by rising edge
        var risingEdge = FrameChangeTriggerCoreEngine.Evaluate(state, arrival, 8, 8, "CV_8U", 1, parameters, monotonicNowMs: 1800);
        risingEdge.Triggered.Should().BeFalse();
        risingEdge.Reason.Should().Be("rising_edge_suppressed");

        // No-change frame resets rising edge
        var clear = FrameChangeTriggerCoreEngine.Evaluate(state, bg, 8, 8, "CV_8U", 1, parameters, monotonicNowMs: 1900);
        clear.Triggered.Should().BeFalse();
        clear.Reason.Should().Be("below_threshold");

        // Resolution change deterministically rebuilds baseline
        var smallBg = Enumerable.Repeat((byte)50, 16).ToArray();
        var rebuilt = FrameChangeTriggerCoreEngine.Evaluate(state, smallBg, 4, 4, "CV_8U", 1, parameters, monotonicNowMs: 2000);
        rebuilt.Triggered.Should().BeFalse();
        rebuilt.Reason.Should().Be("baseline");
        rebuilt.TotalPixels.Should().Be(16);
    }

    [Fact]
    public void StateStore_ShouldEnforceMaxStatesLruEvictionAndEmaBlend()
    {
        using var store = new FrameChangeTriggerCoreStateStore(
            stateTtl: TimeSpan.FromMinutes(30),
            cleanupInterval: TimeSpan.Zero,
            maxStates: 2);
        var t0 = new DateTime(2026, 12, 19, 1, 0, 0, DateTimeKind.Utc);
        var emaParams = FrameChangeTriggerParsedParameters.LineFastDefault with
        {
            ReferenceUpdateMode = FrameChangeTriggerCoreReferenceMode.ExponentialMovingAverage,
            ReferenceUpdateAlpha = 0.5,
            CooldownMs = 0,
            MinChangePixels = 1,
            MinChangeRatio = 0.01
        };

        var k1 = ExecutionStateKey.ForOperator(Guid.NewGuid());
        var k2 = ExecutionStateKey.ForOperator(Guid.NewGuid());
        var k3 = ExecutionStateKey.ForOperator(Guid.NewGuid());

        store.Evaluate(k1, [10, 10, 10, 10], 2, 2, "CV_8U", 1, emaParams, 100, t0);
        store.Evaluate(k2, [10, 10, 10, 10], 2, 2, "CV_8U", 1, emaParams, 200, t0);
        store.Evaluate(k3, [10, 10, 10, 10], 2, 2, "CV_8U", 1, emaParams, 300, t0);

        store.ActiveStateCount.Should().Be(2);

        // k1 was evicted as oldest; calling it again rebuilds baseline
        var k1Rebuilt = store.Evaluate(k1, [200, 200, 200, 200], 2, 2, "CV_8U", 1, emaParams, 400, t0);
        k1Rebuilt.Reason.Should().Be("baseline");

        // EMA blend updates reference toward 200 without snapping completely
        var k1Next = store.Evaluate(k1, [200, 200, 200, 200], 2, 2, "CV_8U", 1, emaParams, 500, t0);
        k1Next.Triggered.Should().BeFalse();
        k1Next.Reason.Should().Be("below_threshold");
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("FrameChangeTrigger", OperatorType.FrameChangeTrigger, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, value?.GetType().Name ?? "object", value!));
        }

        return op;
    }
}
