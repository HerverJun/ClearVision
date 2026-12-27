using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ResultJudgmentCoreTests
{
    [Theory]
    [InlineData("Equal", ResultJudgmentCondition.Equal)]
    [InlineData("equal", ResultJudgmentCondition.Equal)]
    [InlineData(" NotEqual ", ResultJudgmentCondition.NotEqual)]
    [InlineData("GreaterThan", ResultJudgmentCondition.GreaterThan)]
    [InlineData("LessThan", ResultJudgmentCondition.LessThan)]
    [InlineData("GreaterOrEqual", ResultJudgmentCondition.GreaterOrEqual)]
    [InlineData("LessOrEqual", ResultJudgmentCondition.LessOrEqual)]
    [InlineData("Range", ResultJudgmentCondition.Range)]
    public void TryParseCondition_WithSupportedValues_ShouldParse(string raw, ResultJudgmentCondition expected)
    {
        ResultJudgmentCore.TryParseCondition(raw, out var actual).Should().BeTrue();
        actual.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Contains")]
    [InlineData("In")]
    [InlineData("Between")]
    public void TryParseCondition_WithUnsupportedValues_ShouldFail(string? raw)
    {
        ResultJudgmentCore.TryParseCondition(raw, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("1,234.56")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1e309")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    public void TryParseDoubleInvariant_WithInvalidStrings_ShouldFail(string raw)
    {
        ResultJudgmentCore.TryParseDoubleInvariant(raw, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryParseDoubleInvariant_WithBoolean_ShouldFail(bool raw)
    {
        ResultJudgmentCore.TryParseDoubleInvariant(raw, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void TryParseDoubleInvariant_WithNonFiniteDouble_ShouldFail(double raw)
    {
        ResultJudgmentCore.TryParseDoubleInvariant(raw, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void TryParseDoubleInvariant_WithNonFiniteFloat_ShouldFail(float raw)
    {
        ResultJudgmentCore.TryParseDoubleInvariant(raw, out _).Should().BeFalse();
    }

    [Fact]
    public void TryParseDoubleInvariant_WithJsonElementVariants_ShouldEnforceStrictRules()
    {
        using var numDoc = JsonDocument.Parse("42.5");
        using var strDoc = JsonDocument.Parse("\"12.75\"");
        using var thousandsDoc = JsonDocument.Parse("\"1,000\"");
        using var infDoc = JsonDocument.Parse("\"Infinity\"");
        using var nanDoc = JsonDocument.Parse("\"NaN\"");
        using var trueDoc = JsonDocument.Parse("true");
        using var falseDoc = JsonDocument.Parse("false");
        using var nullDoc = JsonDocument.Parse("null");

        ResultJudgmentCore.TryParseDoubleInvariant(numDoc.RootElement, out var n1).Should().BeTrue();
        n1.Should().Be(42.5);
        ResultJudgmentCore.TryParseDoubleInvariant(strDoc.RootElement, out var n2).Should().BeTrue();
        n2.Should().Be(12.75);
        ResultJudgmentCore.TryParseDoubleInvariant(thousandsDoc.RootElement, out _).Should().BeFalse();
        ResultJudgmentCore.TryParseDoubleInvariant(infDoc.RootElement, out _).Should().BeFalse();
        ResultJudgmentCore.TryParseDoubleInvariant(nanDoc.RootElement, out _).Should().BeFalse();
        ResultJudgmentCore.TryParseDoubleInvariant(trueDoc.RootElement, out _).Should().BeFalse();
        ResultJudgmentCore.TryParseDoubleInvariant(falseDoc.RootElement, out _).Should().BeFalse();
        ResultJudgmentCore.TryParseDoubleInvariant(nullDoc.RootElement, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_WithNullOperator_ShouldFailClosed()
    {
        ResultJudgmentCore.TryResolveParameters(null, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryResolveParameters_WithUnknownParameter_ShouldFailClosed()
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("UnknownParam", "x", "string"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("UnknownParam");
    }

    [Fact]
    public void TryResolveParameters_WithDuplicateParameter_ShouldFailClosed()
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Equal", "string"));
        op.AddParameter(TestHelpers.CreateParameter("condition", "NotEqual", "string"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("Duplicate");
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void TryResolveParameters_WithInvalidMinConfidence_ShouldFailClosed(double minConfidence)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("MinConfidence", minConfidence, "double"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("1,000")]
    public void TryResolveParameters_WithNonFiniteOrInvalidMinConfidenceString_ShouldFailClosed(string minConfidence)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("MinConfidence", minConfidence, "string"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(-1e-6)]
    [InlineData(1_000_000.01)]
    public void TryResolveParameters_WithInvalidAbsTolerance_ShouldFailClosed(double absTol)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("NumericAbsTolerance", absTol, "double"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1,000")]
    public void TryResolveParameters_WithNonFiniteOrInvalidAbsToleranceString_ShouldFailClosed(string absTol)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("NumericAbsTolerance", absTol, "string"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(-1e-6)]
    [InlineData(1.01)]
    public void TryResolveParameters_WithInvalidRelTolerance_ShouldFailClosed(double relTol)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("NumericRelTolerance", relTol, "double"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("-Infinity")]
    [InlineData("1,000")]
    public void TryResolveParameters_WithNonFiniteOrInvalidRelToleranceString_ShouldFailClosed(string relTol)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("NumericRelTolerance", relTol, "string"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("", "10")]
    [InlineData("   ", "10")]
    [InlineData("10", "")]
    [InlineData("1,000", "2000")]
    [InlineData("NaN", "10")]
    [InlineData("10", "Infinity")]
    [InlineData("20", "10")]
    public void TryResolveParameters_WithInvalidRangeBounds_ShouldFailClosed(string min, string max)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Range", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", min, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", max, "string"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_InRangeMode_ShouldIgnoreDirtyExpectValue()
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Range", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValue", "not-a-number-NaN-1,000", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", "10", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", "20", "string"));

        ResultJudgmentCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        parameters.Condition.Should().Be(ResultJudgmentCondition.Range);
        parameters.ExpectMinNumeric.Should().Be(10.0);
        parameters.ExpectMaxNumeric.Should().Be(20.0);
        parameters.ExpectValue.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Equal")]
    [InlineData("NotEqual")]
    [InlineData("GreaterThan")]
    [InlineData("LessThan")]
    [InlineData("GreaterOrEqual")]
    [InlineData("LessOrEqual")]
    public void TryResolveParameters_InNonRangeMode_ShouldIgnoreDirtyRangeBounds(string condition)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("Condition", condition, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValue", "15.5", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", "invalid-min", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", "Infinity", "string"));

        ResultJudgmentCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        parameters.ExpectValueMin.Should().BeEmpty();
        parameters.ExpectValueMax.Should().BeEmpty();
        parameters.ExpectMinNumeric.Should().BeNull();
        parameters.ExpectMaxNumeric.Should().BeNull();
    }

    [Theory]
    [InlineData("GreaterThan", "")]
    [InlineData("LessThan", "abc")]
    [InlineData("GreaterOrEqual", "1,000")]
    [InlineData("LessOrEqual", "NaN")]
    [InlineData("GreaterThan", "Infinity")]
    public void TryResolveParameters_WithNumericComparisonAndInvalidExpectValue_ShouldFailClosed(string condition, string expectValue)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("Condition", condition, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValue", expectValue, "string"));

        ResultJudgmentCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_WithBlankFieldName_ShouldFallbackToDefaultValue()
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "   ", "string"));

        ResultJudgmentCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        parameters.FieldName.Should().Be(ResultJudgmentCore.DefaultFieldName);
    }

    [Fact]
    public void NearlyEqual_WithOppositeExtremeDoubles_ShouldNotOverflowAndReturnFalse()
    {
        ResultJudgmentCore.NearlyEqual(1e308, -1e308, 0.0, 1.0).Should().BeFalse();
        ResultJudgmentCore.NearlyEqual(-1e308, 1e308, 1e6, 1.0).Should().BeFalse();
        ResultJudgmentCore.NearlyEqual(double.MaxValue, -double.MaxValue, 0.0, 1.0).Should().BeFalse();
    }

    [Fact]
    public void NearlyEqual_WithIdenticalExtremeDoubles_ShouldReturnTrue()
    {
        ResultJudgmentCore.NearlyEqual(1e308, 1e308, 0.0, 0.0).Should().BeTrue();
        ResultJudgmentCore.NearlyEqual(-1e308, -1e308, 0.0, 0.0).Should().BeTrue();
    }

    [Fact]
    public void NearlyEqual_WithNonFiniteValues_ShouldReturnFalse()
    {
        ResultJudgmentCore.NearlyEqual(double.NaN, double.NaN, 1.0, 1.0).Should().BeFalse();
        ResultJudgmentCore.NearlyEqual(double.PositiveInfinity, double.PositiveInfinity, 1.0, 1.0).Should().BeFalse();
        ResultJudgmentCore.NearlyEqual(double.NegativeInfinity, double.NegativeInfinity, 1.0, 1.0).Should().BeFalse();
    }

    [Theory]
    [InlineData(10.0, 10.005, 0.01, 0.0, true)]
    [InlineData(10.0, 10.02, 0.01, 0.0, false)]
    [InlineData(1000.0, 1000.5, 0.0, 0.001, true)]
    [InlineData(-10.0, 10.0, 20.0, 0.0, true)]
    [InlineData(-10.0, 10.0, 19.9, 0.0, false)]
    public void NearlyEqual_WithAbsAndRelTolerance_ShouldEvaluateCorrectly(double a, double b, double absTol, double relTol, bool expected)
    {
        ResultJudgmentCore.NearlyEqual(a, b, absTol, relTol).Should().Be(expected);
    }

    [Fact]
    public void ResolveActualValue_ShouldPreferExactCaseBeforeIgnoreCase()
    {
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["score"] = 10,
            ["Score"] = 99
        };

        ResultJudgmentCore.ResolveActualValue(inputs, "Score").Should().Be(99);
        ResultJudgmentCore.ResolveActualValue(inputs, "score").Should().Be(10);
        ResultJudgmentCore.ResolveActualValue(inputs, "SCORE").Should().Be(10);
    }

    [Fact]
    public void NormalizeInputValue_WithAllJsonValueKinds_ShouldNormalizeToClrTypes()
    {
        using var trueDoc = JsonDocument.Parse("true");
        using var falseDoc = JsonDocument.Parse("false");
        using var intDoc = JsonDocument.Parse("123");
        using var doubleDoc = JsonDocument.Parse("12.34");
        using var strDoc = JsonDocument.Parse("\"OK-1\"");
        using var nullDoc = JsonDocument.Parse("null");

        ResultJudgmentCore.NormalizeInputValue(trueDoc.RootElement).Should().Be(true);
        ResultJudgmentCore.NormalizeInputValue(falseDoc.RootElement).Should().Be(false);
        ResultJudgmentCore.NormalizeInputValue(intDoc.RootElement).Should().Be(123L);
        ResultJudgmentCore.NormalizeInputValue(doubleDoc.RootElement).Should().Be(12.34);
        ResultJudgmentCore.NormalizeInputValue(strDoc.RootElement).Should().Be("OK-1");
        ResultJudgmentCore.NormalizeInputValue(nullDoc.RootElement).Should().BeNull();
    }

    [Fact]
    public void Evaluate_WithAllSevenConditions_ShouldMatchExpectedSemantics()
    {
        Evaluate("Equal", "10", 10.0).IsOk.Should().BeTrue();
        Evaluate("NotEqual", "10", 11.0).IsOk.Should().BeTrue();
        Evaluate("GreaterThan", "10", 10.5).IsOk.Should().BeTrue();
        Evaluate("GreaterThan", "10", 10.0).IsOk.Should().BeFalse();
        Evaluate("LessThan", "10", 9.5).IsOk.Should().BeTrue();
        Evaluate("LessThan", "10", 10.0).IsOk.Should().BeFalse();
        Evaluate("GreaterOrEqual", "10", 10.0).IsOk.Should().BeTrue();
        Evaluate("LessOrEqual", "10", 10.0).IsOk.Should().BeTrue();

        var rangeOp = CreateOp();
        rangeOp.AddParameter(TestHelpers.CreateParameter("Condition", "Range", "string"));
        rangeOp.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", "5", "string"));
        rangeOp.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", "15", "string"));
        ResultJudgmentCore.TryResolveParameters(rangeOp, out var rangeParams, out _).Should().BeTrue();
        ResultJudgmentCore.Evaluate(rangeParams, new Dictionary<string, object> { ["Value"] = 10 }).IsOk.Should().BeTrue();
        ResultJudgmentCore.Evaluate(rangeParams, new Dictionary<string, object> { ["Value"] = 20 }).IsOk.Should().BeFalse();
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Evaluate_WithNonFiniteActualValue_ShouldAlwaysReturnNg(double actual)
    {
        Evaluate("NotEqual", "0", actual).IsOk.Should().BeFalse();
        Evaluate("Equal", "0", actual).IsOk.Should().BeFalse();
        Evaluate("GreaterThan", "0", actual).IsOk.Should().BeFalse();
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Evaluate_WithNonFiniteConfidence_ShouldReturnMinConfidenceGateNg(double confidence)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Equal", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValue", "1", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinConfidence", 0.0, "double"));
        ResultJudgmentCore.TryResolveParameters(op, out var parameters, out _).Should().BeTrue();

        var res = ResultJudgmentCore.Evaluate(parameters, new Dictionary<string, object>
        {
            ["Value"] = 1,
            ["Confidence"] = confidence
        });

        res.IsOk.Should().BeFalse();
        res.Condition.Should().Be("MinConfidenceGate");
    }

    [Fact]
    public void ParameterRules_ShouldDeclareSingleAtomCnfAndOptionalDefaults()
    {
        var type = typeof(ResultJudgmentOperator);

        var genDeps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToList();
        genDeps.Should().Contain(d => d.DependencyType == typeof(ResultJudgmentCore));

        var meta = type.GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var paramAttrs = type.GetCustomAttributes<OperatorParamAttribute>().ToDictionary(p => p.Name);
        paramAttrs["ExpectValue"].IsRequired.Should().BeFalse();
        paramAttrs["ExpectValueMin"].IsRequired.Should().BeFalse();
        paramAttrs["ExpectValueMax"].IsRequired.Should().BeFalse();

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>().ToList();
        rules.Should().HaveCount(3);

        var expectValueRule = rules.Single(r => r.Parameter == "ExpectValue");
        expectValueRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        expectValueRule.RequiredWhenAll.Should().BeNullOrEmpty();
        expectValueRule.DisabledWhenAll.Should().Equal("Condition==Range");
        expectValueRule.HiddenWhenAll.Should().Equal("Condition==Range");
        expectValueRule.IgnoredWhenAll.Should().Equal("Condition==Range");

        var minRule = rules.Single(r => r.Parameter == "ExpectValueMin");
        minRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        minRule.RequiredWhenAll.Should().BeNullOrEmpty();
        minRule.DisabledWhenAll.Should().Equal("Condition!=Range");
        minRule.HiddenWhenAll.Should().Equal("Condition!=Range");
        minRule.IgnoredWhenAll.Should().Equal("Condition!=Range");

        var maxRule = rules.Single(r => r.Parameter == "ExpectValueMax");
        maxRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        maxRule.RequiredWhenAll.Should().BeNullOrEmpty();
        maxRule.DisabledWhenAll.Should().Equal("Condition!=Range");
        maxRule.HiddenWhenAll.Should().Equal("Condition!=Range");
        maxRule.IgnoredWhenAll.Should().Equal("Condition!=Range");
    }

    private static Operator CreateOp() => new("test", OperatorType.ResultJudgment, 0, 0);

    private static ResultJudgmentEvaluationResult Evaluate(string condition, string expect, object actual)
    {
        var op = CreateOp();
        op.AddParameter(TestHelpers.CreateParameter("Condition", condition, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValue", expect, "string"));
        ResultJudgmentCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        return ResultJudgmentCore.Evaluate(parameters, new Dictionary<string, object> { ["Value"] = actual });
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData(" nan ")]
    public void Evaluate_WithNonFiniteTextOrJsonValueUnderNotEqual_ShouldFailClosedAsNg(string nonFiniteText)
    {
        var textRes = Evaluate("NotEqual", "0", nonFiniteText);
        textRes.IsOk.Should().BeFalse();
        textRes.Details.Should().Contain("finite");

        var jsonTextRes = Evaluate("NotEqual", "0", System.Text.Json.Nodes.JsonValue.Create(nonFiniteText)!);
        jsonTextRes.IsOk.Should().BeFalse();
        jsonTextRes.Details.Should().Contain("finite");
    }

    [Fact]
    public void Evaluate_WithJsonValueDoubleNaNAndValidNumber_ShouldUnwrapCorrectly()
    {
        var nanRes = Evaluate("NotEqual", "0", System.Text.Json.Nodes.JsonValue.Create(double.NaN)!);
        nanRes.IsOk.Should().BeFalse();

        var okRes = Evaluate("Equal", "42", System.Text.Json.Nodes.JsonValue.Create(42L)!);
        okRes.IsOk.Should().BeTrue();
    }
}
