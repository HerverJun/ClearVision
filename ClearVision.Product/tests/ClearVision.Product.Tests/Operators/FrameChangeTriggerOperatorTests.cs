using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class FrameChangeTriggerOperatorTests : IDisposable
{
    private readonly IDisposable _authorityScope = TestExecutionAuthorityScope.Enter();
    private readonly FrameChangeTriggerOperator _operator =
        new(Substitute.For<ILogger<FrameChangeTriggerOperator>>());

    public void Dispose() => _authorityScope.Dispose();

    [Fact]
    public void OperatorType_ShouldBeFrameChangeTrigger()
    {
        _operator.OperatorType.Should().Be(OperatorType.FrameChangeTrigger);
    }

    [Fact]
    public async Task ExecuteAsync_FirstFrame_ShouldBuildBaselineAndShortCircuit()
    {
        using var image = CreateGrayImage(16, 16, 10);

        var result = await _operator.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
        {
            ["Image"] = image
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.ShouldShortCircuitFlow.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Triggered"].Should().Be(false);
        result.OutputData["Reason"].Should().Be("baseline");
        result.OutputData["BaselineReady"].Should().Be(true);
        result.OutputData.Should().ContainKeys(
            "TotalPixels",
            "CooldownRemainingMs",
            "EffectivePixelThreshold",
            "EffectiveMinChangeRatio");
    }

    [Fact]
    public async Task ExecuteAsync_WithLargeRoiChange_ShouldTrigger()
    {
        using var first = CreateGrayImage(16, 16, 10);
        using var second = CreateGrayImage(16, 16, 240);
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["CooldownMs"] = 0,
            ["MinChangeRatio"] = 0.1,
            ["MinChangePixels"] = 10
        });

        await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = first });
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = second });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.ShouldShortCircuitFlow.Should().BeFalse();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Triggered"].Should().Be(true);
        result.OutputData["Reason"].Should().Be("change_detected");
        Convert.ToDouble(result.OutputData["ChangeScore"]).Should().BeGreaterThan(0.9);
    }

    [Fact]
    public async Task ExecuteAsync_ShortCircuitDisabled_ShouldPassUntriggeredFrameDownstream()
    {
        using var first = CreateGrayImage(16, 16, 10);
        using var second = CreateGrayImage(16, 16, 12);
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["ShortCircuitWhenNotTriggered"] = false,
            ["MinChangeRatio"] = 0.9,
            ["MinChangePixels"] = 200
        });

        await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = first });
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = second });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.ShouldShortCircuitFlow.Should().BeFalse();
        result.OutputData!["Triggered"].Should().Be(false);
        result.OutputData["Reason"].Should().Be("below_threshold");
    }

    [Fact]
    public async Task ExecuteAsync_RoiPastImageBoundary_ShouldClampWithoutThrowing()
    {
        using var image = CreateGrayImage(16, 16, 10);
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["RoiX"] = 99,
            ["RoiY"] = 99,
            ["RoiW"] = 50,
            ["RoiH"] = 50
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = image });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["RoiX"].Should().Be(15);
        result.OutputData["RoiY"].Should().Be(15);
        result.OutputData["RoiW"].Should().Be(1);
        result.OutputData["RoiH"].Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_InvalidParameterType_ShouldReturnDiagnosticFailure()
    {
        using var image = CreateGrayImage(16, 16, 10);
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Enabled"] = "not-a-bool"
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = image });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Enabled");
        result.ErrorMessage.Should().Contain("boolean");
    }

    [Fact]
    public void ValidateParameters_ShouldRejectHardenedBoundaryViolations()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["MinChangePixels"] = -1,
            ["CooldownMs"] = 60_001,
            ["RoiX"] = -1,
            ["BlurSize"] = 4,
            ["NormalizeMode"] = "Invalid"
        });

        var validation = _operator.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        string.Join("; ", validation.Errors).Should().Contain("MinChangePixels");
        string.Join("; ", validation.Errors).Should().Contain("CooldownMs");
        string.Join("; ", validation.Errors).Should().Contain("RoiX");
        string.Join("; ", validation.Errors).Should().Contain("BlurSize");
        string.Join("; ", validation.Errors).Should().Contain("NormalizeMode");
    }

    [Fact]
    public async Task ExecuteAsync_WithinCooldown_ShouldShortCircuitDuplicateArrival()
    {
        using var first = CreateGrayImage(16, 16, 10);
        using var second = CreateGrayImage(16, 16, 240);
        using var third = CreateGrayImage(16, 16, 20);
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["CooldownMs"] = 10_000,
            ["MinChangeRatio"] = 0.1,
            ["MinChangePixels"] = 10
        });

        await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = first });
        var triggered = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = second });
        var duplicate = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = third });

        triggered.ShouldShortCircuitFlow.Should().BeFalse();
        duplicate.IsSuccess.Should().BeTrue(duplicate.ErrorMessage);
        duplicate.ShouldShortCircuitFlow.Should().BeTrue();
        duplicate.OutputData!["Reason"].Should().Be("cooldown");
    }

    [Fact]
    public async Task ExecuteAsync_DifferentOperatorInstances_ShouldKeepIndependentBaselines()
    {
        using var dark = CreateGrayImage(16, 16, 10);
        using var brightForSecondOperator = CreateGrayImage(16, 16, 240);
        using var brightForFirstOperator = CreateGrayImage(16, 16, 240);
        var parameters = new Dictionary<string, object>
        {
            ["CooldownMs"] = 0,
            ["MinChangeRatio"] = 0.1,
            ["MinChangePixels"] = 10
        };
        var firstOperator = CreateOperator(parameters);
        var secondOperator = CreateOperator(parameters);

        await _operator.ExecuteAsync(firstOperator, new Dictionary<string, object> { ["Image"] = dark });
        var secondOperatorFirstFrame = await _operator.ExecuteAsync(secondOperator, new Dictionary<string, object> { ["Image"] = brightForSecondOperator });
        var firstOperatorSecondFrame = await _operator.ExecuteAsync(firstOperator, new Dictionary<string, object> { ["Image"] = brightForFirstOperator });

        secondOperatorFirstFrame.IsSuccess.Should().BeTrue(secondOperatorFirstFrame.ErrorMessage);
        secondOperatorFirstFrame.ShouldShortCircuitFlow.Should().BeTrue();
        secondOperatorFirstFrame.OutputData!["Triggered"].Should().Be(false);
        secondOperatorFirstFrame.OutputData["Reason"].Should().Be("baseline");

        firstOperatorSecondFrame.IsSuccess.Should().BeTrue(firstOperatorSecondFrame.ErrorMessage);
        firstOperatorSecondFrame.ShouldShortCircuitFlow.Should().BeFalse();
        firstOperatorSecondFrame.OutputData!["Triggered"].Should().Be(true);
        firstOperatorSecondFrame.OutputData["Reason"].Should().Be("change_detected");
    }

    [Fact]
    public async Task ExecuteAsync_Supports8U16U32F_AcrossC1C3C4_AndRejectsNonFinite32F()
    {
        var parameters = new Dictionary<string, object>
        {
            ["CooldownMs"] = 0,
            ["MinChangeRatio"] = 0.1,
            ["MinChangePixels"] = 10
        };

        var layouts = new (MatType Type, Scalar Low, Scalar High)[]
        {
            (MatType.CV_8UC1, new Scalar(10), new Scalar(240)),
            (MatType.CV_8UC3, new Scalar(10, 10, 10), new Scalar(240, 240, 240)),
            (MatType.CV_8UC4, new Scalar(10, 10, 10, 255), new Scalar(240, 240, 240, 255)),
            (MatType.CV_16UC1, new Scalar(2000), new Scalar(60000)),
            (MatType.CV_16UC3, new Scalar(2000, 2000, 2000), new Scalar(60000, 60000, 60000)),
            (MatType.CV_16UC4, new Scalar(2000, 2000, 2000, 65535), new Scalar(60000, 60000, 60000, 65535)),
            (MatType.CV_32FC1, new Scalar(0.05), new Scalar(0.95)),
            (MatType.CV_32FC3, new Scalar(0.05, 0.05, 0.05), new Scalar(0.95, 0.95, 0.95)),
            (MatType.CV_32FC4, new Scalar(0.05, 0.05, 0.05, 1.0), new Scalar(0.95, 0.95, 0.95, 1.0))
        };

        foreach (var (matType, low, high) in layouts)
        {
            var op = CreateOperator(parameters);
            using var frame1 = new ImageWrapper(new Mat(16, 16, matType, low));
            using var frame2 = new ImageWrapper(new Mat(16, 16, matType, high));

            var baseline = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = frame1 });
            baseline.IsSuccess.Should().BeTrue($"{matType}: {baseline.ErrorMessage}");
            baseline.OutputData!["Reason"].Should().Be("baseline");
            using var baselineOut = baseline.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;

            var changed = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = frame2 });
            changed.IsSuccess.Should().BeTrue($"{matType}: {changed.ErrorMessage}");
            changed.OutputData!["Triggered"].Should().Be(true);
            changed.OutputData["Reason"].Should().Be("change_detected");
            using var changedOut = changed.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        }

        // Reject NaN and Infinity for CV_32F
        var floatOp = CreateOperator(parameters);
        using var nanMat = new Mat(16, 16, MatType.CV_32FC1, new Scalar(0.2));
        nanMat.Set(4, 4, float.NaN);
        using var nanWrapper = new ImageWrapper(nanMat);
        var nanResult = await _operator.ExecuteAsync(floatOp, new Dictionary<string, object> { ["Image"] = nanWrapper });
        nanResult.IsSuccess.Should().BeFalse();
        nanResult.ErrorMessage.Should().Contain(FrameChangeTriggerCore.FailureCodeNonFiniteInput);

        using var infMat = new Mat(16, 16, MatType.CV_32FC1, new Scalar(0.2));
        infMat.Set(4, 4, float.PositiveInfinity);
        using var infWrapper = new ImageWrapper(infMat);
        var infResult = await _operator.ExecuteAsync(floatOp, new Dictionary<string, object> { ["Image"] = infWrapper });
        infResult.IsSuccess.Should().BeFalse();
        infResult.ErrorMessage.Should().Contain(FrameChangeTriggerCore.FailureCodeNonFiniteInput);
    }

    [Fact]
    public async Task ExecuteAsync_ResolutionChange_ShouldRebuildBaseline_AndDisabledShouldPassThrough()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["CooldownMs"] = 0,
            ["MinChangeRatio"] = 0.1,
            ["MinChangePixels"] = 10
        });

        using var small = CreateGrayImage(16, 16, 10);
        using var resized = CreateGrayImage(32, 32, 240);

        var first = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = small });
        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        first.OutputData!["Reason"].Should().Be("baseline");
        using var firstOut = first.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;

        var afterResize = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = resized });
        afterResize.IsSuccess.Should().BeTrue(afterResize.ErrorMessage);
        afterResize.ShouldShortCircuitFlow.Should().BeTrue();
        afterResize.OutputData!["Reason"].Should().Be("baseline");
        afterResize.OutputData["TotalPixels"].Should().Be(1024);
        using var afterResizeOut = afterResize.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;

        // Disabled mode passes through without short-circuit (use a fresh ImageWrapper since ExecuteAsync released `small`)
        using var disabledImg = CreateGrayImage(16, 16, 10);
        var disabledOp = CreateOperator(new Dictionary<string, object> { ["Enabled"] = false });
        var disabledResult = await _operator.ExecuteAsync(disabledOp, new Dictionary<string, object> { ["Image"] = disabledImg });
        disabledResult.IsSuccess.Should().BeTrue(disabledResult.ErrorMessage);
        disabledResult.ShouldShortCircuitFlow.Should().BeFalse();
        disabledResult.OutputData!["Triggered"].Should().Be(true);
        disabledResult.OutputData["Reason"].Should().Be("disabled");
        using var disabledOut = disabledResult.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
    }

    [Fact]
    public async Task ExecuteAsync_LowercaseImageInputKey_ShouldNormalizeInPlaceWithoutFailure()
    {
        using var image = CreateGrayImage(16, 16, 20);
        var inputs = new Dictionary<string, object> { ["image"] = image };

        var result = await _operator.ExecuteAsync(CreateOperator(), inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var resultOut = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("image");
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("FrameChangeTrigger", OperatorType.FrameChangeTrigger, 0, 0);
        if (parameters == null)
        {
            return op;
        }

        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, value.GetType().Name, value));
        }

        return op;
    }

    private static ImageWrapper CreateGrayImage(int width, int height, byte value)
    {
        var mat = new Mat(height, width, MatType.CV_8UC1, new Scalar(value));
        return new ImageWrapper(mat);
    }
}
