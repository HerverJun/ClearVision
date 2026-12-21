using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ResultJudgmentOperatorTests
{
    private readonly ResultJudgmentOperator _operator;

    public ResultJudgmentOperatorTests()
    {
        _operator = new ResultJudgmentOperator(Substitute.For<ILogger<ResultJudgmentOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeResultJudgment()
    {
        _operator.OperatorType.Should().Be(OperatorType.ResultJudgment);
    }

    [Fact]
    public async Task ExecuteAsync_WithNumericEqualWithinTolerance_ShouldReturnOk()
    {
        var op = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Equal", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValue", "10.0", "string"));
        op.AddParameter(TestHelpers.CreateParameter("NumericAbsTolerance", 0.01, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NumericRelTolerance", 0.0, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = 10.005
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(true);
        result.OutputData["JudgmentResult"].Should().Be("OK");
    }

    [Fact]
    public async Task ExecuteAsync_WithLowConfidence_ShouldReturnConfidenceGateNg()
    {
        var op = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinConfidence", 0.8, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = 1,
            ["Confidence"] = 0.5
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(false);
        result.OutputData["Condition"].Should().Be("MinConfidenceGate");
        result.OutputData["Details"].Should().Be("Confidence below MinConfidence");
    }

    [Fact]
    public void ValidateParameters_WithInvalidMinConfidence_ShouldReturnInvalid()
    {
        var op = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinConfidence", 1.5, "double"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(true, "true", true)]
    [InlineData(false, "true", false)]
    [InlineData(false, "false", true)]
    public async Task ExecuteAsync_WithBooleanEqual_ShouldUseBooleanSemantics(
        bool actual,
        string expected,
        bool expectedOk)
    {
        var op = CreateJudgment("Equal", expected);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = actual
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(expectedOk);
    }

    [Theory]
    [InlineData(10.0, true)]
    [InlineData(15.0, true)]
    [InlineData(20.0, true)]
    [InlineData(9.0, false)]
    [InlineData(21.0, false)]
    public async Task ExecuteAsync_WithRange_ShouldIncludeBothBoundaries(double actual, bool expectedOk)
    {
        var op = CreateJudgment("Range", string.Empty);
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", "10", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", "20", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = actual
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(expectedOk);
    }

    [Theory]
    [InlineData("ABC-123", true)]
    [InlineData("abc-123", false)]
    [InlineData("XYZ", false)]
    public async Task ExecuteAsync_WithExpectedCode_ShouldUseExactStringSemantics(string actual, bool expectedOk)
    {
        var op = CreateJudgment("Equal", "ABC-123");

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = actual
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(expectedOk);
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingActualValue_ShouldFailClosed()
    {
        var op = CreateJudgment("NotEqual", "forbidden");

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(false);
        result.OutputData["Details"].Should().Be("Actual value is missing.");
    }

    [Fact]
    public async Task ExecuteAsync_WithRequiredButMissingConfidence_ShouldFailClosed()
    {
        var op = CreateJudgment("Equal", "ripe");
        op.AddParameter(TestHelpers.CreateParameter("MinConfidence", 0.8, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = "ripe"
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(false);
        result.OutputData["Condition"].Should().Be("MinConfidenceGate");
        result.OutputData["Details"].Should().Be("Confidence is missing or invalid");
    }

    [Fact]
    public void ValidateParameters_WithRangeMinGreaterThanMax_ShouldReturnInvalid()
    {
        var op = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Range", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", "25", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", "10", "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithRangeMinGreaterThanMax_ShouldReturnFailure()
    {
        var op = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Range", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", "25", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", "10", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = 15 });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("ExpectValueMin");
    }

    [Theory]
    [InlineData("", "10")]
    [InlineData("10", "")]
    [InlineData("1,000", "2000")]
    [InlineData("NaN", "10")]
    [InlineData("10", "Infinity")]
    public async Task ExecuteAsync_WithInvalidRangeBounds_ShouldReturnFailure(string min, string max)
    {
        var op = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Range", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", min, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", max, "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = 10 });

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_InRangeMode_ShouldIgnoreDirtyExpectValue()
    {
        var op = CreateJudgment("Range", "dirty-NaN-1,000");
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", "10", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", "20", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = 15 });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(true);
        result.OutputData["JudgmentValue"].Should().Be("1");
    }

    [Fact]
    public async Task ExecuteAsync_InNonRangeMode_ShouldIgnoreDirtyRangeBounds()
    {
        var op = CreateJudgment("GreaterThan", "5");
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", "not-a-number", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", "NaN", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = 10 });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_WithJsonElementInputs_ShouldEvaluateConsistently()
    {
        using var valDoc = JsonDocument.Parse("10.005");
        using var confDoc = JsonDocument.Parse("0.92");

        var op = CreateJudgment("Equal", "10.0");
        op.AddParameter(TestHelpers.CreateParameter("MinConfidence", 0.9, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NumericAbsTolerance", 0.01, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = valDoc.RootElement.Clone(),
            ["Confidence"] = confDoc.RootElement.Clone()
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(true);
        result.OutputData["JudgmentResult"].Should().Be("OK");
    }

    [Fact]
    public async Task ExecuteAsync_WithJsonElementBoolean_ShouldUseBooleanSemantics()
    {
        using var boolDoc = JsonDocument.Parse("true");
        var op = CreateJudgment("Equal", "true");

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = boolDoc.RootElement.Clone()
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_WithOppositeExtremeDoubles_ShouldNotOverflow()
    {
        var op = CreateJudgment("Equal", "-1e308");
        op.AddParameter(TestHelpers.CreateParameter("NumericAbsTolerance", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NumericRelTolerance", 1.0, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = 1e308
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(false);
        result.OutputData["JudgmentValue"].Should().Be("0");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public async Task ExecuteAsync_WithNonFiniteActualValue_ShouldReturnNg(double actual)
    {
        var op = CreateJudgment("NotEqual", "1");

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = actual
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(false);
        result.OutputData["JudgmentResult"].Should().Be("NG");
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatInput_ShouldReturnNg()
    {
        var op = CreateJudgment("NotEqual", "1");

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = float.NaN
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(false);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteConfidence_ShouldReturnMinConfidenceGateNg()
    {
        var op = CreateJudgment("Equal", "1");
        op.AddParameter(TestHelpers.CreateParameter("MinConfidence", 0.5, "double"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = 1,
            ["Confidence"] = double.NaN
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(false);
        result.OutputData["Condition"].Should().Be("MinConfidenceGate");
    }

    [Fact]
    public async Task ExecuteAsync_WithFieldNameCaseCollision_ShouldPreferExactCaseMatch()
    {
        var op = CreateJudgment("Equal", "99");
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Score", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["score"] = 10,
            ["Score"] = 99
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["IsOk"].Should().Be(true);
        result.OutputData["ActualValue"].Should().Be("99");
    }

    [Fact]
    public async Task ExecuteAsync_WithThousandsSeparatorInNumericString_ShouldNotParseAsNumber()
    {
        var op = CreateJudgment("GreaterThan", "1,000");

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = 2000
        });

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithUnsupportedCondition_ShouldReturnInvalid()
    {
        var op = CreateJudgment("Contains", "abc");

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithUnknownAndDuplicateParameters_ShouldReturnInvalid()
    {
        var unknownOp = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        unknownOp.AddParameter(TestHelpers.CreateParameter("ExtraParam", 1, "int"));
        _operator.ValidateParameters(unknownOp).IsValid.Should().BeFalse();

        var dupOp = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        dupOp.AddParameter(TestHelpers.CreateParameter("Condition", "Equal", "string"));
        dupOp.AddParameter(TestHelpers.CreateParameter("condition", "NotEqual", "string"));
        _operator.ValidateParameters(dupOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithOutOfRangeAbsAndRelTolerance_ShouldReturnInvalid()
    {
        var absOp = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        absOp.AddParameter(TestHelpers.CreateParameter("NumericAbsTolerance", 1_000_001.0, "double"));
        _operator.ValidateParameters(absOp).IsValid.Should().BeFalse();

        var relOp = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        relOp.AddParameter(TestHelpers.CreateParameter("NumericRelTolerance", 1.5, "double"));
        _operator.ValidateParameters(relOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithFlowExecutorInjectedParametersAndContext_ShouldSucceed()
    {
        var op = CreateJudgment("Range", string.Empty);
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMin", "9.5", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValueMax", "10.5", "string"));

        var flowInputs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["FieldName"] = "Value",
            ["Condition"] = "Range",
            ["ExpectValueMin"] = "9.5",
            ["ExpectValueMax"] = "10.5",
            ["__spatial_context"] = "ctx",
            ["Value"] = 10.0
        };

        var result = await _operator.ExecuteAsync(op, flowInputs);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["IsOk"].Should().Be(true);
    }

    private static Operator CreateJudgment(string condition, string expected)
    {
        var op = new Operator("test", OperatorType.ResultJudgment, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", condition, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectValue", expected, "string"));
        return op;
    }
}
