// ConditionalBranchOperatorTests.cs
// ConditionalBranchOperatorTests测试

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ConditionalBranchOperatorTests
{
    private readonly ConditionalBranchOperator _operator;

    public ConditionalBranchOperatorTests()
    {
        _operator = new ConditionalBranchOperator(Substitute.For<ILogger<ConditionalBranchOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeConditionalBranch()
    {
        _operator.OperatorType.Should().Be(OperatorType.ConditionalBranch);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.ConditionalBranch, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidValue_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.ConditionalBranch, 0, 0);
        var inputs = new Dictionary<string, object> { { "Value", 42.0 } };
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Result");
    }

    [Fact]
    public async Task ExecuteAsync_WithNestedFieldName_ShouldEvaluateExpandedNumericCondition()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Measurement.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThanOrEqual", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "98.5", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Measurement"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["ActualValue"].Should().Be(98.5);
        result.OutputData["ActualSource"].Should().Be("Field");
        result.OutputData["True"].Should().BeSameAs(payload);
        result.OutputData["False"].Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_WithJsonStringFieldName_ShouldEvaluateNestedField()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Measurement.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThanOrEqual", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "98.5", "string"));
        var payload = """{"Measurement":{"Score":98.5,"Status":"OK"}}""";

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["ActualValue"].Should().Be(98.5);
        result.OutputData["ActualSource"].Should().Be("Field");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithJsonArrayIndexFieldName_ShouldEvaluateIndexedField()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Measurements.1.Status", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Equal", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "OK", "string"));
        var payload = """{"Measurements":[{"Status":"NG"},{"Status":"OK"}]}""";

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["ActualValue"].Should().Be("OK");
        result.OutputData["ActualSource"].Should().Be("Field");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithBracketJsonArrayIndexFieldName_ShouldEvaluateIndexedField()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Measurements[1].Status", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Equal", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "OK", "string"));
        var payload = """{"Measurements":[{"Status":"NG"},{"Status":"OK"}]}""";

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["ActualValue"].Should().Be("OK");
        result.OutputData["ActualSource"].Should().Be("Field");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithNumericToleranceAndEqual_ShouldAcceptSmallMeasurementDrift()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Measurement.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Equal", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "98.5", "string"));
        op.AddParameter(TestHelpers.CreateParameter("NumericTolerance", 0.001, "double"));
        var payload = new Dictionary<string, object>
        {
            ["Measurement"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5004
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["NumericTolerance"].Should().Be(0.001);
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithNumericToleranceAndNotEqual_ShouldRejectValuesOutsideTolerance()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Measurement.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "NotEqual", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "98.5", "string"));
        op.AddParameter(TestHelpers.CreateParameter("NumericTolerance", 0.001, "double"));
        var payload = new Dictionary<string, object>
        {
            ["Measurement"] = new Dictionary<string, object>
            {
                ["Score"] = 98.502
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingFieldNameAndDefaultPolicy_ShouldUseInputValueFallback()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "IsNotEmpty", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Status"] = "OK"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["ActualValue"].Should().BeSameAs(payload);
        result.OutputData["ActualSource"].Should().Be("ValueFallback");
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingFieldNameAndFailOnMissingField_ShouldFailClosed()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("FailOnMissingField", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThanOrEqual", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "98", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Status"] = "OK"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Parsed.Score");
    }

    [Fact]
    public async Task ExecuteAsync_WithCompareFieldName_ShouldCompareAgainstUpstreamValue()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareFieldName", "Threshold.Value", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "999", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThanOrEqual", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5
            },
            ["Threshold"] = new Dictionary<string, object>
            {
                ["Value"] = 98.0
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["CompareValue"].Should().Be("98");
        result.OutputData["CompareFieldName"].Should().Be("Threshold.Value");
        result.OutputData["CompareSource"].Should().Be("Field");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithCompareInput_ShouldPreferDynamicInputOverStaticValue()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "999", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThanOrEqual", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload,
            ["Compare"] = 98.0
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["CompareValue"].Should().Be("98");
        result.OutputData["CompareSource"].Should().Be("Input");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithCompareInputFieldName_ShouldReadVariableReadStyleOutput()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareFieldName", "Value", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "999", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThanOrEqual", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5
            }
        };
        var variableReadOutput = new Dictionary<string, object>
        {
            ["Value"] = 98.0,
            ["VariableId"] = "threshold.score",
            ["Version"] = 3
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload,
            ["Compare"] = variableReadOutput
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["CompareValue"].Should().Be("98");
        result.OutputData["CompareFieldName"].Should().Be("Value");
        result.OutputData["CompareSource"].Should().Be("InputField");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingCompareFieldName_ShouldFailClosed()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareFieldName", "Threshold.Value", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "0", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThanOrEqual", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Threshold.Value");
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingCompareInputFieldName_ShouldFailClosed()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareFieldName", "Value", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "0", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThanOrEqual", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload,
            ["Compare"] = new Dictionary<string, object>
            {
                ["Version"] = 3
            }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Compare input field");
        result.ErrorMessage.Should().Contain("Value");
    }

    [Fact]
    public async Task ExecuteAsync_WithNgTextAndIsFalse_ShouldRouteTrueBranch()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Status", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "IsFalse", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Status"] = "NG"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithStaticInRange_ShouldRouteTrueBranch()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InRange", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMin", 98.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMax", 99.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NumericTolerance", 0.01, "double"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 97.995
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["RangeMin"].Should().Be(98.0);
        result.OutputData["RangeMax"].Should().Be(99.0);
        result.OutputData["RangeSource"].Should().Be("Parameters");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithDynamicRangeFromCompareInput_ShouldUseRangeBounds()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareFieldName", "Value", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InRange", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMin", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMax", 1.0, "double"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5
            }
        };
        var variableReadOutput = new Dictionary<string, object>
        {
            ["Value"] = new Dictionary<string, object>
            {
                ["Min"] = 98.0,
                ["Max"] = 99.0
            },
            ["VariableId"] = "threshold.score.range",
            ["Version"] = 4
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload,
            ["Compare"] = variableReadOutput
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["CompareSource"].Should().Be("InputField");
        result.OutputData["RangeSource"].Should().Be("CompareValue");
        result.OutputData["RangeMin"].Should().Be(98.0);
        result.OutputData["RangeMax"].Should().Be(99.0);
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithNotInRange_ShouldRouteTrueBranchWhenOutsideLimits()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "NotInRange", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMin", 98.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMax", 99.0, "double"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 101.0
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithDefaultTextComparison_ShouldRemainCaseSensitive()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Status", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Equal", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "OK", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Status"] = "ok"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(false);
        result.OutputData["IgnoreCase"].Should().Be(false);
        result.OutputData["False"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithIgnoreCaseTextComparison_ShouldRouteTrueBranch()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Status", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Contains", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "ACK:OK", "string"));
        op.AddParameter(TestHelpers.CreateParameter("IgnoreCase", true, "bool"));
        var payload = new Dictionary<string, object>
        {
            ["Status"] = "ack:ok;score=98.5"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["IgnoreCase"].Should().Be(true);
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithIgnoreCaseRegex_ShouldRouteTrueBranch()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Status", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Matches", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "^ack:(ok|pass)$", "string"));
        op.AddParameter(TestHelpers.CreateParameter("IgnoreCase", true, "bool"));
        var payload = new Dictionary<string, object>
        {
            ["Status"] = "ACK:PASS"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithInListAndIgnoreCase_ShouldRouteTrueBranch()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Status", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InList", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "OK,PASS,READY", "string"));
        op.AddParameter(TestHelpers.CreateParameter("IgnoreCase", true, "bool"));
        var payload = new Dictionary<string, object>
        {
            ["Status"] = "pass"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["CompareListDelimiter"].Should().Be(",");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithAdditionalCompareListDelimiters_ShouldRouteTrueBranch()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Status", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InList", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "OK;PASS,READY", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareListDelimiter", ",", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareListDelimiters", ";", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Status"] = "PASS"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["CompareListDelimiter"].Should().Be(",");
        result.OutputData["CompareListDelimiters"].Should().Be(";");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithInListJsonArrayCompareValue_ShouldRouteTrueBranch()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Status", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InList", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", """["OK","PASS","READY"]""", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Status"] = "PASS"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithNotInListAndDynamicCompareInput_ShouldRouteTrueBranch()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Code", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareFieldName", "Value", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "NotInList", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareListDelimiter", ";", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Code"] = "E05"
            }
        };
        var allowedCodes = new Dictionary<string, object>
        {
            ["Value"] = "OK;PASS;READY"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload,
            ["Compare"] = allowedCodes
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["CompareSource"].Should().Be("InputField");
        result.OutputData["CompareListDelimiter"].Should().Be(";");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithInListNumericTolerance_ShouldAcceptEquivalentValue()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InList", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "97.5,98.5,99.5", "string"));
        op.AddParameter(TestHelpers.CreateParameter("NumericTolerance", 0.001, "double"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5004
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithRangeJsonObjectCompareValue_ShouldUseConfiguredBounds()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("FieldName", "Parsed.Score", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InRange", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", """{"Min":98.0,"Max":99.0}""", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Parsed"] = new Dictionary<string, object>
            {
                ["Score"] = 98.5
            }
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        result.OutputData["RangeMin"].Should().Be(98.0);
        result.OutputData["RangeMax"].Should().Be(99.0);
        result.OutputData["RangeSource"].Should().Be("CompareValue");
        result.OutputData["True"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonNumericGreaterThan_ShouldRouteFalseAndExposeEvaluationError()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThan", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "98.5", "string"));
        var payload = new Dictionary<string, object>
        {
            ["Score"] = "unreadable"
        };

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = payload
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(false);
        result.OutputData["EvaluationSuccess"].Should().Be(false);
        result.OutputData["EvaluationError"].Should().Be("Condition 'GreaterThan' requires numeric ActualValue and CompareValue.");
        result.OutputData["True"].Should().BeNull();
        result.OutputData["False"].Should().BeSameAs(payload);
    }

    [Fact]
    public async Task ExecuteAsync_WithStrictEvaluationError_ShouldReturnFailure()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThan", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "98.5", "string"));
        op.AddParameter(TestHelpers.CreateParameter("FailOnEvaluationError", true, "bool"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = "not-a-number"
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Be("Condition 'GreaterThan' requires numeric ActualValue and CompareValue.");
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidRegexCondition_ShouldExposeEvaluationError()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "Matches", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "(", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = "OK-123"
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(false);
        result.OutputData["EvaluationSuccess"].Should().Be(false);
        result.OutputData["EvaluationError"].Should().BeAssignableTo<string>().Which.Should().Contain("Condition 'Matches' regex is invalid");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("测试", OperatorType.ConditionalBranch, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidRange_ShouldBeInvalid()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InRange", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMin", 99.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMax", 98.0, "double"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithInListAndEmptyDelimiter_ShouldBeInvalid()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InList", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareListDelimiter", string.Empty, "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseInsensitivePortsAndExtraKey_ShouldNormalizeInPlaceAndSucceed()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThan", "string"));
        var inputs = new Dictionary<string, object>
        {
            ["value"] = 10.5,
            ["compare"] = 10.0,
            ["_FrameworkMeta"] = "preserve"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(true);
        inputs.Should().ContainKey("Value");
        inputs.Should().ContainKey("Compare");
        inputs["_FrameworkMeta"].Should().Be("preserve");
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseConflictPorts_ShouldFailClosed()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        var inputs = new Dictionary<string, object>
        {
            ["Value"] = 10.0,
            ["value"] = 20.0
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("-0.1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1,000")]
    public async Task ExecuteAsync_WithInvalidNumericTolerance_ShouldFailWithoutClamping(string rawTolerance)
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("NumericTolerance", rawTolerance, "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = 10.0
        });

        result.IsSuccess.Should().BeFalse();
        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteRangeBounds_ShouldFailExecutionAndValidation()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "InRange", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMin", "NaN", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RangeMax", "Infinity", "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = 0.5
        });

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithJsonValueNaN_ShouldHandleWithoutException()
    {
        var op = new Operator("branch", OperatorType.ConditionalBranch, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThan", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CompareValue", "1.0", "string"));
        var nanInput = System.Text.Json.Nodes.JsonValue.Create(double.NaN)!;

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Value"] = nanInput
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Result"].Should().Be(false);
        result.OutputData["EvaluationSuccess"].Should().Be(false);
    }

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersionAndGenerationDependency()
    {
        var meta = (ClearVision.Product.Core.Attributes.OperatorMetaAttribute?)Attribute.GetCustomAttribute(
            typeof(ConditionalBranchOperator),
            typeof(ClearVision.Product.Core.Attributes.OperatorMetaAttribute));
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var deps = Attribute.GetCustomAttributes(
            typeof(ConditionalBranchOperator),
            typeof(ClearVision.Product.Core.Attributes.OperatorGenerationDependencyAttribute))
            .Cast<ClearVision.Product.Core.Attributes.OperatorGenerationDependencyAttribute>()
            .ToArray();
        deps.Should().Contain(d => d.DependencyType == typeof(ConditionalBranchCore));
    }

    [Fact]
    public async Task ExecuteAsync_WithNullValueIsEmptyIndexerFieldAndDuplicateParams_ShouldHandleSafely()
    {
        // 1. IsEmpty with explicit null Value routes to True
        var opEmpty = new Operator("branch-empty", OperatorType.ConditionalBranch, 0, 0);
        opEmpty.AddParameter(TestHelpers.CreateParameter("Condition", "IsEmpty", "string"));
        var emptyRes = await _operator.ExecuteAsync(opEmpty, new Dictionary<string, object> { ["Value"] = null! });
        emptyRes.IsSuccess.Should().BeTrue(emptyRes.ErrorMessage);
        emptyRes.OutputData!["Result"].Should().Be(true);

        // 2. Reflection lookup on indexed property "Item" must not throw TargetParameterCountException
        var opIdx = new Operator("branch-idx", OperatorType.ConditionalBranch, 0, 0);
        opIdx.AddParameter(TestHelpers.CreateParameter("Condition", "IsEmpty", "string"));
        opIdx.AddParameter(TestHelpers.CreateParameter("FieldName", "Item", "string"));
        opIdx.AddParameter(TestHelpers.CreateParameter("FailOnMissingField", true, "bool"));
        var idxRes = await _operator.ExecuteAsync(opIdx, new Dictionary<string, object> { ["Value"] = new List<string> { "a" } });
        idxRes.IsSuccess.Should().BeFalse();
        idxRes.ErrorMessage.Should().Contain("was not found");

        // 3. Duplicate case-insensitive parameters must fail closed
        var opDup = new Operator("branch-dup", OperatorType.ConditionalBranch, 0, 0);
        opDup.AddParameter(TestHelpers.CreateParameter("Condition", "Equal", "string"));
        opDup.AddParameter(TestHelpers.CreateParameter("condition", "NotEqual", "string"));
        _operator.ValidateParameters(opDup).IsValid.Should().BeFalse();
        (await _operator.ExecuteAsync(opDup, new Dictionary<string, object> { ["Value"] = 1 })).IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("IsEmpty", true)]
    [InlineData("IsNotEmpty", false)]
    public async Task FlowExecutionService_WithNullValueOnActiveBranch_ShouldDistinguishActiveFromInactiveBranch(
        string condition,
        bool expectedResult)
    {
        var trueInputsObserved = new List<Dictionary<string, object>>();
        var falseInputsObserved = new List<Dictionary<string, object>>();

        var spyExecutor = Substitute.For<ClearVision.Product.Core.Operators.IOperatorExecutor>();
        spyExecutor.OperatorType.Returns(OperatorType.Comment);
        spyExecutor.ValidateParameters(Arg.Any<Operator>()).Returns(ClearVision.Product.Core.Operators.ValidationResult.Valid());
        spyExecutor.ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var node = callInfo.ArgAt<Operator>(0);
                var captured = callInfo.ArgAt<Dictionary<string, object>?>(1) ?? new Dictionary<string, object>();
                if (node.Name == "OnTrue")
                {
                    trueInputsObserved.Add(new Dictionary<string, object>(captured));
                }
                else if (node.Name == "OnFalse")
                {
                    falseInputsObserved.Add(new Dictionary<string, object>(captured));
                }

                return Task.FromResult(ClearVision.Product.Core.Operators.OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    ["Output"] = "observed"
                }));
            });

        var factory = new ClearVision.Product.Infrastructure.Services.OperatorFactory();
        var branch = factory.CreateOperator(OperatorType.ConditionalBranch, "Branch", 0, 0);
        branch.Parameters.First(p => p.Name == "Condition").SetValue(condition);

        var onTrue = factory.CreateOperator(OperatorType.Comment, "OnTrue", 200, 0);
        var onFalse = factory.CreateOperator(OperatorType.Comment, "OnFalse", 200, 120);

        var flow = new OperatorFlow("null-branch-routing");
        flow.AddOperator(branch);
        flow.AddOperator(onTrue);
        flow.AddOperator(onFalse);

        var trueOutPort = branch.OutputPorts.First(p => p.Name == "True");
        var falseOutPort = branch.OutputPorts.First(p => p.Name == "False");
        var trueInPort = onTrue.InputPorts.First(p => p.Name == "Input");
        var falseInPort = onFalse.InputPorts.First(p => p.Name == "Input");
        flow.AddConnection(new ClearVision.Product.Core.ValueObjects.OperatorConnection(branch.Id, trueOutPort.Id, onTrue.Id, trueInPort.Id));
        flow.AddConnection(new ClearVision.Product.Core.ValueObjects.OperatorConnection(branch.Id, falseOutPort.Id, onFalse.Id, falseInPort.Id));

        using var engine = new ClearVision.Product.Infrastructure.Services.FlowExecutionService(
            new ClearVision.Product.Core.Operators.IOperatorExecutor[] { _operator, spyExecutor },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ClearVision.Product.Infrastructure.Services.FlowExecutionService>.Instance,
            new ClearVision.Product.Core.Services.VariableContext());

        var flowResult = await engine.ExecuteFlowAsync(flow, new Dictionary<string, object> { ["Value"] = null! });
        flowResult.IsSuccess.Should().BeTrue(flowResult.ErrorMessage);

        trueInputsObserved.Should().ContainSingle();
        falseInputsObserved.Should().ContainSingle();

        if (expectedResult)
        {
            trueInputsObserved[0].Should().ContainKey("Input").WhoseValue.Should().BeNull();
            trueInputsObserved[0].Should().ContainKey("ConditionResult").WhoseValue.Should().Be(true);
            falseInputsObserved[0].Should().NotContainKey("Input");
            falseInputsObserved[0].Should().NotContainKey("ConditionResult");
        }
        else
        {
            falseInputsObserved[0].Should().ContainKey("Input").WhoseValue.Should().BeNull();
            falseInputsObserved[0].Should().ContainKey("ConditionResult").WhoseValue.Should().Be(false);
            trueInputsObserved[0].Should().NotContainKey("Input");
            trueInputsObserved[0].Should().NotContainKey("ConditionResult");
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithJsonNumberCompareValueUnderDeDeCulture_ShouldPreserveInvariantFormatting()
    {
        var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            using var doc = System.Text.Json.JsonDocument.Parse("1.5");
            var op = new Operator("branch-de", OperatorType.ConditionalBranch, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Condition", "GreaterThan", "string"));
            op.AddParameter(TestHelpers.CreateParameter("CompareValue", doc.RootElement.Clone(), "string"));

            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = 2.0 });
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["Result"].Should().Be(true);
            result.OutputData["CompareValue"].Should().Be("1.5");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previousCulture;
        }
    }
}
