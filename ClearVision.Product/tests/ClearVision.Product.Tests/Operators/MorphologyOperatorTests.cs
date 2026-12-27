// MorphologyOperatorTests.cs
// MorphologyOperatorTests测试

using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class MorphologyOperatorTests
{
    private readonly MorphologyOperator _operator;

    public MorphologyOperatorTests()
    {
        _operator = new MorphologyOperator(Substitute.For<ILogger<MorphologyOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeMorphology()
    {
        _operator.OperatorType.Should().Be(OperatorType.Morphology);
    }

    [Fact]
    public void Metadata_ShouldExposeChineseLegacyDisplayName()
    {
        var metadata = typeof(MorphologyOperator).GetCustomAttribute<OperatorMetaAttribute>();

        metadata.Should().NotBeNull();
        metadata!.DisplayName.Should().Be("形态学（旧版）");
        metadata.Description.Should().Contain("旧版图像形态学节点");
        metadata.Description.Should().NotContain("Legacy image morphology node");
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.Morphology, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.Morphology, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("测试", OperatorType.Morphology, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithOutOfRangeKernelSizeOrAnchor_ShouldRejectWithoutClamping()
    {
        var op = new Operator("测试", OperatorType.Morphology, 0, 0);
        op.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "KernelSize", "Kernel Size", "", "int", 99));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();

        var badAnchorOp = new Operator("测试", OperatorType.Morphology, 0, 0);
        badAnchorOp.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "KernelSize", "Kernel Size", "", "int", 3));
        badAnchorOp.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "AnchorX", "Anchor X", "", "int", 3));

        _operator.ValidateParameters(badAnchorOp).IsValid.Should().BeFalse();
        (await _operator.ExecuteAsync(badAnchorOp, new Dictionary<string, object>())).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseInsensitiveImageKeys_ShouldReject()
    {
        var op = new Operator("测试", OperatorType.Morphology, 0, 0);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = "a",
            ["image"] = "b"
        });

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithSingleAxisNegativeOneAnchor_ShouldRespectExplicitAxisInsteadOfResettingBoth()
    {
        var impulse = new OpenCvSharp.Mat(9, 9, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.Black);
        impulse.Set<byte>(4, 4, 220);
        using var image = new ImageWrapper(impulse);

        var op = new Operator("测试", OperatorType.Morphology, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Operation", "Dilate", "string"));
        op.AddParameter(TestHelpers.CreateParameter("KernelSize", 3, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AnchorX", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("AnchorY", -1, "int"));

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outImg = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;

        // X 锚点为 0 -> 向左扩展至 [2..4]（x=5 保持 0）；Y 锚点居中 1 -> 上下对称 [3..5]
        outImg.MatReadOnly.At<byte>(4, 2).Should().Be(220);
        outImg.MatReadOnly.At<byte>(4, 5).Should().Be(0);
        outImg.MatReadOnly.At<byte>(3, 4).Should().Be(220);
        outImg.MatReadOnly.At<byte>(5, 4).Should().Be(220);
    }

    [Fact]
    public async Task ExecuteAsync_WithFloat32NaNOrUnsupportedDepth_ShouldFailClosed()
    {
        var op = new Operator("测试", OperatorType.Morphology, 0, 0);

        var nanMat = new OpenCvSharp.Mat(5, 5, OpenCvSharp.MatType.CV_32FC1, new OpenCvSharp.Scalar(1.0));
        nanMat.Set<float>(2, 2, float.NaN);
        using var nanImg = new ImageWrapper(nanMat);
        var nanRes = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(nanImg));
        nanRes.IsSuccess.Should().BeFalse();

        using var f64Img = new ImageWrapper(new OpenCvSharp.Mat(5, 5, OpenCvSharp.MatType.CV_64FC1, new OpenCvSharp.Scalar(1.0)));
        var f64Res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(f64Img));
        f64Res.IsSuccess.Should().BeFalse();

        using var u16Img = new ImageWrapper(new OpenCvSharp.Mat(5, 5, OpenCvSharp.MatType.CV_16UC1, new OpenCvSharp.Scalar(1000)));
        var u16Res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(u16Img));
        u16Res.IsSuccess.Should().BeTrue(u16Res.ErrorMessage);
        ((ImageWrapper)u16Res.OutputData!["Image"]).Dispose();
    }
}
