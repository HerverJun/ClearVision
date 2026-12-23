using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ConditionalBranchCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_WithDifferentCaseAndExtraKey_ShouldNormalizeInPlaceAndPreserveExtra()
    {
        var inputs = new Dictionary<string, object>
        {
            ["value"] = 42.0,
            ["COMPARE"] = 10.0,
            ["_FrameworkKey"] = "keep-me"
        };

        var ok = ConditionalBranchCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.ContainsKey("Value").Should().BeTrue();
        inputs.ContainsKey("Compare").Should().BeTrue();
        inputs.ContainsKey("value").Should().BeFalse();
        inputs.ContainsKey("COMPARE").Should().BeFalse();
        inputs["_FrameworkKey"].Should().Be("keep-me");
    }

    [Theory]
    [InlineData("Value", "value")]
    [InlineData("Compare", "COMPARE")]
    public void TryNormalizeInputPorts_WithDuplicateCaseConflict_ShouldReturnFalse(string firstKey, string secondKey)
    {
        var inputs = new Dictionary<string, object>
        {
            [firstKey] = 1.0,
            [secondKey] = 2.0
        };

        var ok = ConditionalBranchCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("UnknownCondition")]
    [InlineData("")]
    [InlineData("Greater_Than")]
    public void TryValidateAndParseParameters_WithInvalidCondition_ShouldReturnFalse(string condition)
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", condition, "string"));

        var ok = ConditionalBranchCore.TryValidateAndParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1,000")]
    [InlineData("abc")]
    public void TryValidateAndParseParameters_WithInvalidNumericTolerance_ShouldReturnFalse(string rawTolerance)
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("NumericTolerance", rawTolerance, "string"));

        var ok = ConditionalBranchCore.TryValidateAndParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("NumericTolerance");
    }

    [Theory]
    [InlineData("InRange", "NaN", "1.0")]
    [InlineData("Between", "0.0", "Infinity")]
    [InlineData("NotInRange", "1,000", "2000")]
    [InlineData("InRange", "10.0", "5.0")]
    public void TryValidateAndParseParameters_InRangeModeWithInvalidBounds_ShouldReturnFalse(
        string condition,
        string rawMin,
        string rawMax)
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", condition, "string"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMin", rawMin, "string"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMax", rawMax, "string"));

        var ok = ConditionalBranchCore.TryValidateAndParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void TryConvertToDouble_WithDisallowedOrNonFiniteString_ShouldReturnFalse(string text)
    {
        ConditionalBranchCore.TryConvertToDouble(text, out _).Should().BeFalse();
    }

    [Fact]
    public void TryConvertToDouble_WithJsonValueFiniteAndNonFinite_ShouldNotThrow()
    {
        var finiteDouble = JsonValue.Create(12.5);
        var finiteInt = JsonValue.Create(7);
        var finiteString = JsonValue.Create("99.25");
        var thousandsString = JsonValue.Create("1,000");
        var nanValue = JsonValue.Create(double.NaN);
        var infValue = JsonValue.Create(double.PositiveInfinity);

        ConditionalBranchCore.TryConvertToDouble(finiteDouble, out var d).Should().BeTrue();
        d.Should().Be(12.5);

        ConditionalBranchCore.TryConvertToDouble(finiteInt, out var i).Should().BeTrue();
        i.Should().Be(7.0);

        ConditionalBranchCore.TryConvertToDouble(finiteString, out var s).Should().BeTrue();
        s.Should().Be(99.25);

        ConditionalBranchCore.TryConvertToDouble(thousandsString, out _).Should().BeFalse();
        ConditionalBranchCore.TryConvertToDouble(nanValue, out _).Should().BeFalse();
        ConditionalBranchCore.TryConvertToDouble(infValue, out _).Should().BeFalse();
    }

    [Fact]
    public void TryConvertToDouble_WithJsonElement_ShouldRejectThousandsSeparators()
    {
        using var numberDoc = JsonDocument.Parse("42.5");
        using var stringDoc = JsonDocument.Parse("\"42.5\"");
        using var thousandsDoc = JsonDocument.Parse("\"1,000\"");

        ConditionalBranchCore.TryConvertToDouble(numberDoc.RootElement, out var n).Should().BeTrue();
        n.Should().Be(42.5);

        ConditionalBranchCore.TryConvertToDouble(stringDoc.RootElement, out var s).Should().BeTrue();
        s.Should().Be(42.5);

        ConditionalBranchCore.TryConvertToDouble(thousandsDoc.RootElement, out _).Should().BeFalse();
    }

    [Fact]
    public void JsonValueHelpers_ForBoolEmptyAndFormat_ShouldUnwrapCleanly()
    {
        var okText = JsonValue.Create("OK");
        var emptyText = JsonValue.Create("   ");
        var numValue = JsonValue.Create(12.5);

        ConditionalBranchCore.TryConvertToBool(okText, out var boolResult).Should().BeTrue();
        boolResult.Should().BeTrue();

        ConditionalBranchCore.IsEmpty(emptyText).Should().BeTrue();
        ConditionalBranchCore.IsEmpty(okText).Should().BeFalse();

        ConditionalBranchCore.FormatScalar(numValue).Should().Be("12.5");
        ConditionalBranchCore.FormatScalar(okText).Should().Be("OK");
    }
}
