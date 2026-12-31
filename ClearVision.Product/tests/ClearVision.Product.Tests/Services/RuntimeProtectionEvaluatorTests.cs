using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.Services;
using FluentAssertions;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
public sealed class RuntimeProtectionEvaluatorTests
{
    [Fact]
    public void RuntimeConfigNormalize_ShouldKeep30SecondsAndAllowZeroTo86400()
    {
        var config30 = new RuntimeConfig { MissingMaterialTimeoutSeconds = 30 };
        config30.Normalize();
        config30.MissingMaterialTimeoutSeconds.Should().Be(30);

        var configZero = new RuntimeConfig { MissingMaterialTimeoutSeconds = 0 };
        configZero.Normalize();
        configZero.MissingMaterialTimeoutSeconds.Should().Be(0);

        var configNegative = new RuntimeConfig { MissingMaterialTimeoutSeconds = -5 };
        configNegative.Normalize();
        configNegative.MissingMaterialTimeoutSeconds.Should().Be(RuntimeConfig.DefaultMissingMaterialTimeoutSeconds);
    }

    [Fact]
    public void EvaluateOutcome_ShouldTriggerStopOnConsecutiveNg_AndResetOnOk()
    {
        var options = new RuntimeProtectionOptions(
            ApplyProtectionRules: true,
            StopOnConsecutiveNg: 3,
            MissingMaterialTimeoutSeconds: 120,
            ConsecutiveFailureStopThreshold: 5);
        var tracker = new RuntimeProtectionTracker();
        var ngOutcome = new InspectionOutcome(ExecutionOutcome.Succeeded, DecisionOutcome.Ng, "Test", "NG", null, true);
        var okOutcome = new InspectionOutcome(ExecutionOutcome.Succeeded, DecisionOutcome.Ok, "Test", "OK", null, true);

        RuntimeProtectionEvaluator.EvaluateOutcome(options, tracker, ngOutcome).ShouldStop.Should().BeFalse();
        tracker.ConsecutiveNgCount.Should().Be(1);

        RuntimeProtectionEvaluator.EvaluateOutcome(options, tracker, ngOutcome).ShouldStop.Should().BeFalse();
        tracker.ConsecutiveNgCount.Should().Be(2);

        // An OK result resets consecutive NG counter.
        RuntimeProtectionEvaluator.EvaluateOutcome(options, tracker, okOutcome).ShouldStop.Should().BeFalse();
        tracker.ConsecutiveNgCount.Should().Be(0);

        // 3 consecutive NGs trigger stop with structured reason & recovery action.
        RuntimeProtectionEvaluator.EvaluateOutcome(options, tracker, ngOutcome).ShouldStop.Should().BeFalse();
        RuntimeProtectionEvaluator.EvaluateOutcome(options, tracker, ngOutcome).ShouldStop.Should().BeFalse();
        var stopDecision = RuntimeProtectionEvaluator.EvaluateOutcome(options, tracker, ngOutcome);

        stopDecision.ShouldStop.Should().BeTrue();
        stopDecision.TargetStatus.Should().Be(RuntimeStatus.Stopped);
        stopDecision.StopReasonCode.Should().Be(RuntimeStopReasonCodes.ProtectionConsecutiveNg);
        stopDecision.StopReasonMessage.Should().Contain("3/3");
        stopDecision.RecoveryAction.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void EvaluateMissingMaterialWait_ShouldTrackElapsedWithoutIncrementingFailure_AndStopAtTimeout()
    {
        var options = new RuntimeProtectionOptions(
            ApplyProtectionRules: true,
            StopOnConsecutiveNg: 0,
            MissingMaterialTimeoutSeconds: 30,
            ConsecutiveFailureStopThreshold: 5);
        var tracker = new RuntimeProtectionTracker();
        var t0 = new DateTimeOffset(2026, 12, 31, 8, 0, 0, TimeSpan.Zero);

        var first = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(options, tracker, t0);
        first.ShouldStop.Should().BeFalse();
        first.MissingMaterialElapsedSeconds.Should().Be(0);
        tracker.ConsecutiveFailureCount.Should().Be(0);

        var at29s = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(options, tracker, t0.AddSeconds(29));
        at29s.ShouldStop.Should().BeFalse();
        at29s.MissingMaterialElapsedSeconds.Should().BeApproximately(29, 0.01);

        var at30s = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(options, tracker, t0.AddSeconds(30));
        at30s.ShouldStop.Should().BeTrue();
        at30s.TargetStatus.Should().Be(RuntimeStatus.Stopped);
        at30s.StopReasonCode.Should().Be(RuntimeStopReasonCodes.ProtectionMissingMaterial);
        at30s.RecoveryAction.Should().NotBeNullOrWhiteSpace();
        tracker.ConsecutiveFailureCount.Should().Be(0);

        // An actual inspection outcome clears missing-material wait timer.
        var okOutcome = new InspectionOutcome(ExecutionOutcome.Succeeded, DecisionOutcome.Ok, "Test", "OK", null, true);
        RuntimeProtectionEvaluator.EvaluateOutcome(options, tracker, okOutcome);
        tracker.MissingMaterialWaitStartedAtUtc.Should().BeNull();
        tracker.MissingMaterialElapsedSeconds.Should().BeNull();
    }

    [Fact]
    public void EvaluateFailure_ShouldTripCircuitBreakerOnThreshold()
    {
        var options = new RuntimeProtectionOptions(
            ApplyProtectionRules: true,
            StopOnConsecutiveNg: 0,
            MissingMaterialTimeoutSeconds: 120,
            ConsecutiveFailureStopThreshold: 2);
        var tracker = new RuntimeProtectionTracker();

        var first = RuntimeProtectionEvaluator.EvaluateFailure(options, tracker, "camera timeout");
        first.ShouldStop.Should().BeFalse();
        first.ConsecutiveFailureCount.Should().Be(1);

        var second = RuntimeProtectionEvaluator.EvaluateFailure(options, tracker, "camera disconnected", isCameraStreamLost: true);
        second.ShouldStop.Should().BeTrue();
        second.TargetStatus.Should().Be(RuntimeStatus.Faulted);
        second.StopReasonCode.Should().Be(RuntimeStopReasonCodes.CameraStreamLost);
        second.StopReasonMessage.Should().Contain("camera disconnected");
        second.RecoveryAction.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Evaluate_WhenProtectionRulesDisabled_ShouldNeverStop()
    {
        var options = new RuntimeProtectionOptions(
            ApplyProtectionRules: false,
            StopOnConsecutiveNg: 1,
            MissingMaterialTimeoutSeconds: 1,
            ConsecutiveFailureStopThreshold: 1);
        var tracker = new RuntimeProtectionTracker();
        var ngOutcome = new InspectionOutcome(ExecutionOutcome.Succeeded, DecisionOutcome.Ng, "Test", "NG", null, true);
        var t0 = DateTimeOffset.UtcNow;

        RuntimeProtectionEvaluator.EvaluateOutcome(options, tracker, ngOutcome).ShouldStop.Should().BeFalse();
        RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(options, tracker, t0).ShouldStop.Should().BeFalse();
        RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(options, tracker, t0.AddSeconds(500)).ShouldStop.Should().BeFalse();
        RuntimeProtectionEvaluator.EvaluateFailure(options, tracker, "boom").ShouldStop.Should().BeFalse();
    }
}
