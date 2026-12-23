using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class RectangleRegionOperatorTests
{
    private readonly RectangleRegionOperator _operator;

    public RectangleRegionOperatorTests()
    {
        _operator = new RectangleRegionOperator(Substitute.For<ILogger<RectangleRegionOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeRectangleRegion()
    {
        _operator.OperatorType.Should().Be(OperatorType.RectangleRegion);
    }

    [Fact]
    public async Task ExecuteAsync_WithRectangleParameters_ShouldEmitRectangleDictionary()
    {
        var op = CreateOperator(12, 14, 40, 22);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().ContainKey("Rectangle");

        var rectangle = result.OutputData!["Rectangle"].Should().BeAssignableTo<IDictionary<string, object>>().Subject;
        Convert.ToInt32(rectangle["X"]).Should().Be(12);
        Convert.ToInt32(rectangle["Y"]).Should().Be(14);
        Convert.ToInt32(rectangle["Width"]).Should().Be(40);
        Convert.ToInt32(rectangle["Height"]).Should().Be(22);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    public void ValidateParameters_WithDegenerateSize_ShouldReject(int width, int height)
    {
        var op = CreateOperator(0, 0, width, height);

        var result = _operator.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.Contains("Width and Height"));
    }

    [Theory]
    [InlineData(-1, 0, 10, 10)]
    [InlineData(0, -5, 10, 10)]
    [InlineData(0, 0, 0, 10)]
    [InlineData(0, 0, 10, -2)]
    public async Task ValidateAndExecute_WithOutOfRangeValues_ShouldRejectWithoutClamping(int x, int y, int width, int height)
    {
        var op = CreateOperator(x, y, width, height);

        var validation = _operator.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData(int.MaxValue, 0, 1, 10)]
    [InlineData(0, int.MaxValue, 10, 1)]
    [InlineData(100, 0, int.MaxValue - 50, 10)]
    [InlineData(0, 100, 10, int.MaxValue - 50)]
    public async Task ValidateAndExecute_WithIntOverflowBounds_ShouldReject(int x, int y, int width, int height)
    {
        var op = CreateOperator(x, y, width, height);

        var validation = _operator.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("Width", "1,000")]
    [InlineData("Height", "12.5")]
    [InlineData("X", 3.5)]
    [InlineData("Y", true)]
    public async Task ValidateAndExecute_WithInvalidIntegerRepresentation_ShouldReject(string paramName, object badValue)
    {
        var op = new Operator("Rectangle Region", OperatorType.RectangleRegion, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, badValue, "int"));

        var validation = _operator.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidNumericStringsAndJsonInt_ShouldSucceed()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("{\"w\":64}");
        var op = new Operator("Rectangle Region", OperatorType.RectangleRegion, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("X", "10", "int"));
        op.AddParameter(TestHelpers.CreateParameter("Y", "20", "int"));
        op.AddParameter(TestHelpers.CreateParameter("Width", doc.RootElement.GetProperty("w").Clone(), "int"));
        op.AddParameter(TestHelpers.CreateParameter("Height", 32, "int"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var rectangle = result.OutputData!["Rectangle"].Should().BeAssignableTo<IDictionary<string, object>>().Subject;
        rectangle["X"].Should().Be(10);
        rectangle["Y"].Should().Be(20);
        rectangle["Width"].Should().Be(64);
        rectangle["Height"].Should().Be(32);
    }

    [Fact]
    public void ValidateParameters_WithDuplicateParameter_ShouldReject()
    {
        var op = new Operator("Rectangle Region", OperatorType.RectangleRegion, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Width", 10, "int"));
        op.AddParameter(TestHelpers.CreateParameter("width", 20, "int"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    private static Operator CreateOperator(int x, int y, int width, int height)
    {
        var op = new Operator("Rectangle Region", OperatorType.RectangleRegion, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("X", x, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Y", y, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Width", width, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Height", height, "int"));
        return op;
    }
}
