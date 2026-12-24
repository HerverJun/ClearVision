using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class MorphologyCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCase_PreserveFrameworkKeys_AndRejectCollisions()
    {
        var inputs = new Dictionary<string, object>
        {
            ["image"] = "placeholder",
            ["__InjectedContext"] = 123
        };

        MorphologyCore.TryNormalizeInputPorts(inputs, out var okError).Should().BeTrue(okError);
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("image");
        inputs.Should().ContainKey("__InjectedContext");

        var collided = new Dictionary<string, object>
        {
            ["Image"] = "a",
            ["image"] = "b"
        };
        MorphologyCore.TryNormalizeInputPorts(collided, out var dupError).Should().BeFalse();
        dupError.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("Erode", "Rect", 3, 1, -1, -1)]
    [InlineData("opening", "Rectangle", 1, 10, 0, 0)]
    [InlineData("Top_Hat", "CrossShape", 51, 5, 50, 0)]
    [InlineData("BlackHat", "Ellipse", 5, 2, -1, 4)]
    public void TryResolveParameters_ValidInputs_ShouldSucceed(
        string operation,
        string shape,
        int kernelSize,
        int iterations,
        int anchorX,
        int anchorY)
    {
        var op = CreateOperator(
            ("Operation", operation),
            ("KernelShape", shape),
            ("KernelSize", kernelSize),
            ("Iterations", iterations),
            ("AnchorX", anchorX),
            ("AnchorY", anchorY));

        MorphologyCore.TryResolveParameters(op, out var resolved, out var error).Should().BeTrue(error);
        resolved.KernelSize.Should().Be(kernelSize);
        resolved.Iterations.Should().Be(iterations);
        resolved.AnchorX.Should().Be(anchorX);
        resolved.AnchorY.Should().Be(anchorY);
    }

    [Theory]
    [InlineData("KernelSize", 0)]
    [InlineData("KernelSize", -3)]
    [InlineData("KernelSize", 52)]
    [InlineData("KernelSize", "1,000")]
    [InlineData("KernelSize", "3.5")]
    [InlineData("KernelSize", "NaN")]
    [InlineData("KernelSize", "Infinity")]
    [InlineData("KernelSize", true)]
    [InlineData("Iterations", 0)]
    [InlineData("Iterations", 11)]
    [InlineData("Iterations", "2.0")]
    [InlineData("AnchorX", -2)]
    [InlineData("AnchorX", 3)]
    [InlineData("AnchorY", -2)]
    [InlineData("AnchorY", 3)]
    [InlineData("Operation", "UnknownOp")]
    [InlineData("KernelShape", "Diamond")]
    public void TryResolveParameters_OutOfRangeOrMalformed_ShouldRejectWithoutClamping(string paramName, object value)
    {
        var op = CreateOperator(("KernelSize", 3), (paramName, value));

        MorphologyCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryResolveParameters_ShouldUnwrapJsonScalarsAndRejectJsonNaNAndBool()
    {
        using var intDoc = JsonDocument.Parse("7");
        var validOp = CreateOperator(
            ("KernelSize", JsonValue.Create(7)!),
            ("Iterations", intDoc.RootElement.Clone()),
            ("AnchorX", JsonValue.Create(6)!),
            ("AnchorY", JsonValue.Create(-1)!));

        MorphologyCore.TryResolveParameters(validOp, out var resolved, out var error).Should().BeTrue(error);
        resolved.KernelSize.Should().Be(7);
        resolved.Iterations.Should().Be(7);
        resolved.AnchorX.Should().Be(6);
        resolved.AnchorY.Should().Be(-1);

        var nanOp = CreateOperator(("KernelSize", JsonValue.Create("NaN")!));
        MorphologyCore.TryResolveParameters(nanOp, out _, out _).Should().BeFalse();

        var infOp = CreateOperator(("KernelSize", JsonValue.Create("Infinity")!));
        MorphologyCore.TryResolveParameters(infOp, out _, out _).Should().BeFalse();

        var boolOp = CreateOperator(("Iterations", JsonValue.Create(true)!));
        MorphologyCore.TryResolveParameters(boolOp, out _, out _).Should().BeFalse();
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("MorphologyTest", OperatorType.Morphology, 0, 0);
        var added = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in parameters)
        {
            added[name] = value;
        }

        foreach (var (name, value) in added)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
