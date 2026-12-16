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
public class PerspectiveTransformOperatorTests
{
    private readonly PerspectiveTransformOperator _operator;

    public PerspectiveTransformOperatorTests()
    {
        _operator = new PerspectiveTransformOperator(Substitute.For<ILogger<PerspectiveTransformOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBePerspectiveTransform()
    {
        _operator.OperatorType.Should().Be(OperatorType.PerspectiveTransform);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
        result.OutputData.Should().ContainKey("TransformMatrix");
    }

    [Fact]
    public async Task ExecuteAsync_WithPointSetJson_ShouldPreferPointSetMode()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SrcPointsJson", "SrcPointsJson", string.Empty, "string", "[[0,0],[180,0],[180,180],[0,180]]"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "DstPointsJson", "DstPointsJson", string.Empty, "string", "[[10,10],[190,20],[180,190],[20,180]]"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OutputWidth", "OutputWidth", string.Empty, "int", 200));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OutputHeight", "OutputHeight", string.Empty, "int", 200));

        using var image = TestHelpers.CreateTestImage(200, 200);
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("PointSetMode");
        result.OutputData!["PointSetMode"].Should().Be("PointSetJsonOrInput");
    }

    [Fact]
    public async Task ExecuteAsync_WithNonCyclicPointOrder_ShouldNotBeTreatedAsDegenerate()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SrcPointsJson", "SrcPointsJson", string.Empty, "string", "[[0,0],[180,0],[0,180],[180,180]]"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "DstPointsJson", "DstPointsJson", string.Empty, "string", "[[10,10],[190,10],[10,190],[190,190]]"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OutputWidth", "OutputWidth", string.Empty, "int", 200));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OutputHeight", "OutputHeight", string.Empty, "int", 200));

        using var image = TestHelpers.CreateTestImage(200, 200);
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.ErrorMessage.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_WithBowtieTwistedPointOrder_ShouldFailClosed()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SrcPointsJson", "SrcPointsJson", string.Empty, "string", "[[0,0],[180,0],[180,180],[0,180]]"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "DstPointsJson", "DstPointsJson", string.Empty, "string", "[[10,10],[190,10],[10,190],[190,190]]"));

        using var image = TestHelpers.CreateTestImage(200, 200);
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("退化");
    }

    [Fact]
    public async Task ExecuteAsync_WithSingleDynamicPortAndValidJsonFallback_ShouldFailClosedWithoutMixing()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SrcPointsJson", "SrcPointsJson", string.Empty, "string", "[[0,0],[180,0],[180,180],[0,180]]"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "DstPointsJson", "DstPointsJson", string.Empty, "string", "[[0,0],[180,0],[180,180],[0,180]]"));

        using var image = TestHelpers.CreateTestImage(200, 200);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["SrcPoints"] = new[]
        {
            new Position(0, 0),
            new Position(180, 0),
            new Position(180, 180),
            new Position(0, 180)
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData(1, "CV_8U")]
    [InlineData(3, "CV_8U")]
    [InlineData(4, "CV_8U")]
    [InlineData(1, "CV_16U")]
    [InlineData(3, "CV_16U")]
    [InlineData(4, "CV_16U")]
    [InlineData(1, "CV_32F")]
    [InlineData(3, "CV_32F")]
    [InlineData(4, "CV_32F")]
    public async Task ExecuteAsync_ShouldPreserveInputDepthAndChannels(int channels, string depthName)
    {
        var matType = (depthName, channels) switch
        {
            ("CV_8U", 1) => MatType.CV_8UC1,
            ("CV_8U", 3) => MatType.CV_8UC3,
            ("CV_8U", 4) => MatType.CV_8UC4,
            ("CV_16U", 1) => MatType.CV_16UC1,
            ("CV_16U", 3) => MatType.CV_16UC3,
            ("CV_16U", 4) => MatType.CV_16UC4,
            ("CV_32F", 1) => MatType.CV_32FC1,
            ("CV_32F", 3) => MatType.CV_32FC3,
            ("CV_32F", 4) => MatType.CV_32FC4,
            _ => throw new ArgumentOutOfRangeException()
        };

        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "OutputWidth", "OutputWidth", string.Empty, "int", 120));
        op.AddParameter(new Parameter(Guid.NewGuid(), "OutputHeight", "OutputHeight", string.Empty, "int", 100));

        using var srcMat = new Mat(120, 120, matType, Scalar.All(depthName == "CV_32F" ? 0.5 : 1000));
        using var wrapper = new ImageWrapper(srcMat.Clone());
        var inputs = new Dictionary<string, object> { ["Image"] = wrapper.AddRef() };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outWrapper.MatReadOnly.Type().Should().Be(matType);
        outWrapper.MatReadOnly.Cols.Should().Be(120);
        outWrapper.MatReadOnly.Rows.Should().Be(100);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatImage_ShouldFailClosed()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        using var srcMat = new Mat(64, 64, MatType.CV_32FC1, Scalar.All(0.5));
        srcMat.Set(10, 10, float.NaN);
        using var wrapper = new ImageWrapper(srcMat.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper.AddRef() });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidPointJson_ShouldFailClosed()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SrcPointsJson", "SrcPointsJson", string.Empty, "string", "[{\"x\":0},{\"x\":180,\"y\":0},{\"x\":180,\"y\":180},{\"x\":0,\"y\":180}]"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "DstPointsJson", "DstPointsJson", string.Empty, "string", "[[0,0],[200,0],[200,200],[0,200]]"));

        using var image = TestHelpers.CreateTestImage(200, 200);
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("SrcPoints");
    }

    [Fact]
    public async Task ExecuteAsync_WithDegeneratePointSet_ShouldFail()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "SrcPointsJson", "SrcPointsJson", string.Empty, "string", "[[0,0],[50,0],[100,0],[150,0]]"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "DstPointsJson", "DstPointsJson", string.Empty, "string", "[[0,0],[200,0],[200,200],[0,200]]"));

        using var image = TestHelpers.CreateTestImage(200, 200);
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("退化");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("test", OperatorType.PerspectiveTransform, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }
}
