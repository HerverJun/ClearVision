using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform", Suites = "DataProcessingPhase1;DataProcessingPhase2")]

public class AggregatorOperatorTests
{
    private readonly AggregatorOperator _operator;

    public AggregatorOperatorTests()
    {
        _operator = new AggregatorOperator(Substitute.For<ILogger<AggregatorOperator>>());
    }

    [Fact]
    public async Task ExecuteAsync_MergeMode_WithMixedValues_ShouldReturnMergedListAndNumericCount()
    {
        var op = CreateOperator("Merge");
        var inputs = new Dictionary<string, object>
        {
            ["Value1"] = 2,
            ["Value2"] = "text",
            ["Value3"] = "NaN"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.IsType<List<object>>(result.OutputData!["Result"]);
        Assert.Equal(1, Convert.ToInt32(result.OutputData["NumericCount"]));
        Assert.Equal(2d, Convert.ToDouble(result.OutputData["MaxValue"]));
        Assert.Equal(2d, Convert.ToDouble(result.OutputData["MinValue"]));
        Assert.Equal(2d, Convert.ToDouble(result.OutputData["Average"]));
    }

    [Fact]
    public async Task ExecuteAsync_AverageMode_WithNoNumericInput_ShouldFail()
    {
        var op = CreateOperator("Average");
        var inputs = new Dictionary<string, object>
        {
            ["Value1"] = "abc",
            ["Value2"] = "Infinity"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("finite numeric input", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_AverageMode_WithFiniteValues_ShouldReturnAverageAndNumericCount()
    {
        var op = CreateOperator("Average");
        var inputs = new Dictionary<string, object>
        {
            ["Value1"] = 3,
            ["Value2"] = "9",
            ["Value3"] = "Infinity"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, Convert.ToInt32(result.OutputData!["NumericCount"]));
        Assert.Equal(6d, Convert.ToDouble(result.OutputData["Result"]));
        Assert.Equal(9d, Convert.ToDouble(result.OutputData["MaxValue"]));
        Assert.Equal(3d, Convert.ToDouble(result.OutputData["MinValue"]));
        Assert.Equal(6d, Convert.ToDouble(result.OutputData["Average"]));
    }

    [Fact]
    public async Task ExecuteAsync_MaxMode_WithNoInputs_ShouldFail()
    {
        var op = CreateOperator("Max");

        var result = await _operator.ExecuteAsync(op, null);

        Assert.False(result.IsSuccess);
        Assert.Contains("finite numeric input", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateParameters_InvalidMode_ShouldFail()
    {
        var op = CreateOperator("Unknown");
        var validation = _operator.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_InvalidMode_ShouldFailAtRuntime()
    {
        var op = CreateOperator("Unknown");

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Value1"] = 1 });

        Assert.False(result.IsSuccess);
        Assert.Contains("Mode", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_CaseInsensitivePorts_ShouldNormalizeAndAggregate()
    {
        var op = CreateOperator("Average");
        var inputs = new Dictionary<string, object>
        {
            ["value1"] = 4,
            ["VALUE2"] = 6,
            ["Mode"] = "IgnoreInjectedParam"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, Convert.ToInt32(result.OutputData!["NumericCount"]));
        Assert.Equal(5d, Convert.ToDouble(result.OutputData["Result"]));
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateCasePort_ShouldFail()
    {
        var op = CreateOperator("Merge");
        var inputs = new Dictionary<string, object>
        {
            ["Value1"] = 1,
            ["value1"] = 2
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("Value1", result.ErrorMessage!);
    }

    [Fact]
    public async Task ExecuteAsync_ExplicitNonFiniteDoubleInput_ShouldFail()
    {
        var op = CreateOperator("Merge");
        var inputs = new Dictionary<string, object>
        {
            ["Value1"] = 2.0,
            ["Value2"] = double.NaN
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("non-finite", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_OverflowSum_ShouldFail()
    {
        var op = CreateOperator("Average");
        var inputs = new Dictionary<string, object>
        {
            ["Value1"] = double.MaxValue,
            ["Value2"] = double.MaxValue
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.False(result.IsSuccess);
        Assert.Contains("overflow", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_BoolAndThousandsSeparator_ShouldNotBeCountedAsNumbers()
    {
        var op = CreateOperator("Merge");
        var inputs = new Dictionary<string, object>
        {
            ["Value1"] = true,
            ["Value2"] = "1,000",
            ["Value3"] = 5
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, Convert.ToInt32(result.OutputData!["NumericCount"]));
        Assert.Equal(5d, Convert.ToDouble(result.OutputData["MaxValue"]));
    }

    [Fact]
    public async Task ExecuteAsync_WithJsonExtractorAnyScalarOutput_ShouldPreserveNumericStatisticsAndRejectJsonBoolOrComma()
    {
        var extractor = new JsonExtractorOperator(Substitute.For<ILogger<JsonExtractorOperator>>());
        var extractNumOp = new Operator("extract-num", OperatorType.JsonExtractor, 0, 0);
        extractNumOp.AddParameter(new Parameter(Guid.NewGuid(), "JsonPath", "JsonPath", "", "string", "$.data"));
        extractNumOp.AddParameter(new Parameter(Guid.NewGuid(), "OutputType", "OutputType", "", "string", "Any"));

        var extracted1 = await extractor.ExecuteAsync(extractNumOp, new Dictionary<string, object> { ["Json"] = """{"data": 12.5}""" });
        var extracted2 = await extractor.ExecuteAsync(extractNumOp, new Dictionary<string, object> { ["Json"] = """{"data": 7.5}""" });
        Assert.True(extracted1.IsSuccess);
        Assert.True(extracted2.IsSuccess);

        var avgOp = CreateOperator("Average");
        var avgResult = await _operator.ExecuteAsync(avgOp, new Dictionary<string, object>
        {
            ["Value1"] = extracted1.OutputData!["Value"],
            ["Value2"] = extracted2.OutputData!["Value"]
        });

        Assert.True(avgResult.IsSuccess, avgResult.ErrorMessage);
        Assert.Equal(2, Convert.ToInt32(avgResult.OutputData!["NumericCount"]));
        Assert.Equal(10.0, Convert.ToDouble(avgResult.OutputData["Result"]), 6);
        Assert.Equal(12.5, Convert.ToDouble(avgResult.OutputData["MaxValue"]), 6);
        Assert.Equal(7.5, Convert.ToDouble(avgResult.OutputData["MinValue"]), 6);

        var mergeOp = CreateOperator("Merge");
        var mergeResult = await _operator.ExecuteAsync(mergeOp, new Dictionary<string, object>
        {
            ["Value1"] = JsonNode.Parse("""{"flag": true}""")!["flag"]!,
            ["Value2"] = JsonNode.Parse("""{"raw": "1,5"}""")!["raw"]!,
            ["Value3"] = JsonValue.Create(20.0)!
        });

        Assert.True(mergeResult.IsSuccess, mergeResult.ErrorMessage);
        Assert.Equal(1, Convert.ToInt32(mergeResult.OutputData!["NumericCount"]));
        Assert.Equal(20.0, Convert.ToDouble(mergeResult.OutputData["MaxValue"]), 6);

        var nanResult = await _operator.ExecuteAsync(CreateOperator("Merge"), new Dictionary<string, object>
        {
            ["Value1"] = JsonValue.Create(double.NaN)!
        });
        Assert.False(nanResult.IsSuccess);
    }

    [Fact]
    public async Task ExecuteAsync_MaxWithDoubleMaxValues_ShouldSucceedAndMergeReturnsIndependentList()
    {
        var maxResult = await _operator.ExecuteAsync(CreateOperator("Max"), new Dictionary<string, object>
        {
            ["Value1"] = double.MaxValue,
            ["Value2"] = double.MaxValue
        });
        Assert.True(maxResult.IsSuccess, maxResult.ErrorMessage);
        Assert.Equal(double.MaxValue, Convert.ToDouble(maxResult.OutputData!["Result"]));

        var mergeResult = await _operator.ExecuteAsync(CreateOperator("Merge"), new Dictionary<string, object>
        {
            ["Value1"] = 1,
            ["Value2"] = 2
        });
        Assert.True(mergeResult.IsSuccess, mergeResult.ErrorMessage);
        var resultList = Assert.IsType<List<object>>(mergeResult.OutputData!["Result"]);
        var mergedList = Assert.IsType<List<object>>(mergeResult.OutputData["MergedList"]);
        Assert.NotSame(resultList, mergedList);
    }

    [Fact]
    public async Task ExecuteAsync_FailurePathWithImageWrapperInput_ShouldNotLeakImageRefCount()
    {
        using var wrapper = new ImageWrapper(new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(10)));
        wrapper.AddRef(); // ExecuteWithLifecycleAsync will release one reference on completion

        var result = await _operator.ExecuteAsync(CreateOperator("Merge"), new Dictionary<string, object>
        {
            ["Value1"] = wrapper,
            ["Value2"] = double.NaN
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(1, wrapper.RefCount);
    }

    private static Operator CreateOperator(string mode)
    {
        var op = new Operator("agg", OperatorType.Aggregator, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "Aggregator mode", "string", mode, isRequired: true));
        return op;
    }
}
