// ImageRotateCoreTests.cs
// ImageRotateCore 纯托管单元测试（零 OpenCV 调用）

using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ImageRotateCoreTests
{
    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("图像旋转测试", OperatorType.ImageRotate, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value));
        }

        return op;
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderAndGenerationDependencies()
    {
        var operatorType = typeof(ImageRotateOperator);

        var providerAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(ImageRotateImageContractProvider));

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToArray();

        dependencies.Should().Contain(typeof(ImageRotateCore));
        dependencies.Should().Contain(typeof(ImageRotateImageContractProvider));
        dependencies.Should().Contain(typeof(ImageContractVariantFactory));
        dependencies.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclareExact28VariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new ImageRotateImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.ImageRotate, ["Image"], OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Should().HaveCount(28);

        // Zero Unknown admission/verification
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);

        // 15 Allowed: (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) x (1, 3, 4)
        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(15);
        allowed.Select(v => v.Depth).Distinct().Should().BeEquivalentTo(["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"]);
        allowed.Select(v => v.Channels).Distinct().Should().BeEquivalentTo([1, 3, 4]);

        // Floating variants must reject non-finite inputs
        allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v => v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite);

        // 13 Rejected: (CV_8S, CV_32S) x (1, 3, 4) + all 7 depths x 2
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        rejected.Should().HaveCount(13);
        rejected.Where(v => v.Channels == 2).Should().HaveCount(7);
        rejected.Where(v => v.Depth is "CV_8S" or "CV_32S" && v.Channels is 1 or 3 or 4).Should().HaveCount(6);
        rejected.Should().NotContain(v => v.ConversionPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TryResolveParameters_WithDefaultOperator_ShouldUseExpectedDefaults()
    {
        var op = CreateOperator();

        var ok = ImageRotateCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.AngleDegrees.Should().Be(0.0);
        parameters.CenterX.Should().Be(-1);
        parameters.CenterY.Should().Be(-1);
        parameters.Scale.Should().Be(1.0);
        parameters.AutoResize.Should().BeTrue();
    }

    [Fact]
    public void TryResolveParameters_WithDuplicateNames_ShouldFail()
    {
        var op = CreateOperator(("Angle", 15.0), ("angle", 30.0));

        var ok = ImageRotateCore.TryResolveParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("重复参数");
    }

    [Theory]
    [InlineData("Angle", "NaN")]
    [InlineData("Angle", "Infinity")]
    [InlineData("Angle", "-Infinity")]
    [InlineData("Angle", "1,000")]
    [InlineData("Angle", true)]
    [InlineData("Angle", 361.0)]
    [InlineData("Angle", -361.0)]
    [InlineData("Scale", 0.0)]
    [InlineData("Scale", -1.0)]
    [InlineData("Scale", 0.05)]
    [InlineData("Scale", 10.5)]
    [InlineData("Scale", "NaN")]
    [InlineData("Scale", false)]
    [InlineData("CenterX", 100001)]
    [InlineData("CenterY", -100001)]
    [InlineData("CenterX", "1,234")]
    [InlineData("CenterY", true)]
    [InlineData("AutoResize", "yes")]
    [InlineData("AutoResize", 1)]
    public void TryResolveParameters_WithInvalidValues_ShouldFail(string name, object? value)
    {
        var op = CreateOperator((name, value));

        var ok = ImageRotateCore.TryResolveParameters(op, out _, out var error);

        ok.Should().BeFalse($"parameter {name}={value} should be rejected");
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryResolveParameters_WithInvariantCultureStrings_ShouldSucceed()
    {
        var op = CreateOperator(
            ("Angle", "45.5"),
            ("CenterX", "20"),
            ("CenterY", "30"),
            ("Scale", "1.25"),
            ("AutoResize", "false"));

        var ok = ImageRotateCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.AngleDegrees.Should().Be(45.5);
        parameters.CenterX.Should().Be(20);
        parameters.CenterY.Should().Be(30);
        parameters.Scale.Should().Be(1.25);
        parameters.AutoResize.Should().BeFalse();
    }

    [Theory]
    [InlineData(0.0, 1.0, 0.0)]
    [InlineData(90.0, 0.0, 1.0)]
    [InlineData(-90.0, 0.0, -1.0)]
    [InlineData(180.0, -1.0, 0.0)]
    [InlineData(-180.0, -1.0, 0.0)]
    [InlineData(270.0, 0.0, -1.0)]
    [InlineData(-270.0, 0.0, 1.0)]
    [InlineData(360.0, 1.0, 0.0)]
    [InlineData(450.0, 0.0, 1.0)]
    public void ComputeExactRotationTrig_ForRightAngleMultiples_ShouldReturnExactValues(
        double angle, double expectedCos, double expectedSin)
    {
        var (_, cos, sin) = ImageRotateCore.ComputeExactRotationTrig(angle);

        cos.Should().Be(expectedCos);
        sin.Should().Be(expectedSin);
    }

    [Theory]
    [InlineData(0.0, 100, 60)]
    [InlineData(90.0, 60, 100)]
    [InlineData(180.0, 100, 60)]
    [InlineData(270.0, 60, 100)]
    [InlineData(-90.0, 60, 100)]
    [InlineData(450.0, 60, 100)]
    public void TryBuildPlan_AutoResizeAtRightAngleMultiples_ShouldHaveZeroJitterExactCanvas(
        double angle, int expectedW, int expectedH)
    {
        var parameters = new ImageRotateParameters(angle, -1, -1, 1.0, true);

        var ok = ImageRotateCore.TryBuildPlan(100, 60, parameters, out var plan, out var error);

        ok.Should().BeTrue(error);
        plan.TargetWidth.Should().Be(expectedW);
        plan.TargetHeight.Should().Be(expectedH);
    }

    [Fact]
    public void TryBuildPlan_Rotate90WithCustomCenterAndAutoResize_ShouldKeepAllCornersInsideCanvas()
    {
        var parameters = new ImageRotateParameters(90.0, 10, 5, 1.0, true);

        var ok = ImageRotateCore.TryBuildPlan(100, 60, parameters, out var plan, out var error);

        ok.Should().BeTrue(error);
        plan.TargetWidth.Should().Be(60);
        plan.TargetHeight.Should().Be(100);

        double[] xs = [0, 99, 99, 0];
        double[] ys = [0, 0, 59, 59];
        for (var i = 0; i < 4; i++)
        {
            var tx = plan.Matrix[0, 0] * xs[i] + plan.Matrix[0, 1] * ys[i] + plan.Matrix[0, 2];
            var ty = plan.Matrix[1, 0] * xs[i] + plan.Matrix[1, 1] * ys[i] + plan.Matrix[1, 2];
            tx.Should().BeInRange(-1e-9, plan.TargetWidth - 1 + 1e-9);
            ty.Should().BeInRange(-1e-9, plan.TargetHeight - 1 + 1e-9);
        }
    }

    [Fact]
    public void TryBuildPlan_WithExplicitNegativeCenterBelowMinusOne_ShouldPreserveExplicitCenterNotSnapToImageCenter()
    {
        var parameters = new ImageRotateParameters(90.0, -20, -15, 1.0, false);

        var ok = ImageRotateCore.TryBuildPlan(100, 60, parameters, out var plan, out var error);

        ok.Should().BeTrue(error);
        plan.CenterX.Should().Be(-20.0);
        plan.CenterY.Should().Be(-15.0);
    }

    [Fact]
    public void TryBuildPlan_WithExtremeScaleExceedingCanvasLimit_ShouldFailGracefully()
    {
        var parameters = new ImageRotateParameters(45.0, -1, -1, 10.0, true);

        var ok = ImageRotateCore.TryBuildPlan(4000, 4000, parameters, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("安全上限");
    }

    [Fact]
    public void TryBuildPlan_WithAutoResizeDisabled_ShouldPreserveSourceDimensions()
    {
        var parameters = new ImageRotateParameters(45.0, -1, -1, 2.0, false);

        var ok = ImageRotateCore.TryBuildPlan(100, 60, parameters, out var plan, out var error);

        ok.Should().BeTrue(error);
        plan.TargetWidth.Should().Be(100);
        plan.TargetHeight.Should().Be(60);
    }
}
