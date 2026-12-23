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

public class UnitConvertOperatorTests
{
    private readonly UnitConvertOperator _operator;

    public UnitConvertOperatorTests()
    {
        _operator = new UnitConvertOperator(Substitute.For<ILogger<UnitConvertOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeUnitConvert()
    {
        Assert.Equal(OperatorType.UnitConvert, _operator.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_PixelToMillimeter_WithManualScale_ShouldReturnExpectedValue()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "Pixel" },
            { "ToUnit", "mm" },
            { "Scale", 0.02 },
            { "UseCalibration", false }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Value", 100.0 } });

        Assert.True(result.IsSuccess);
        Assert.Equal(2.0, Convert.ToDouble(result.OutputData!["Result"]), 6);
        Assert.Equal("mm", result.OutputData["Unit"]);
    }

    [Fact]
    public async Task ExecuteAsync_MmToUm_ShouldReturnExpectedValue()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "mm" },
            { "ToUnit", "um" },
            { "Scale", 1.0 },
            { "UseCalibration", false }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Value", 1.0 } });

        Assert.True(result.IsSuccess);
        Assert.Equal(1000.0, Convert.ToDouble(result.OutputData!["Result"]), 6);
    }

    [Fact]
    public async Task ExecuteAsync_ValueNaN_ShouldFail()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "mm" },
            { "ToUnit", "um" },
            { "Scale", 1.0 },
            { "UseCalibration", false }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Value", double.NaN } });

        Assert.False(result.IsSuccess);
        Assert.Contains("finite", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_ScaleNaN_ShouldFailEvenWhenNoPixelConversion()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "mm" },
            { "ToUnit", "um" },
            { "Scale", "NaN" },
            { "UseCalibration", false }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Value", 1.0 } });

        Assert.False(result.IsSuccess);
        Assert.Contains("Scale", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_UseCalibrationWithoutPixelSize_ShouldFail()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "Pixel" },
            { "ToUnit", "mm" },
            { "Scale", 0.01 },
            { "UseCalibration", true }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Value", 50.0 } });

        Assert.False(result.IsSuccess);
        Assert.Contains("PixelSize", result.ErrorMessage!);
    }

    [Fact]
    public async Task ExecuteAsync_UseCalibrationWithNonFinitePixelSize_ShouldFail()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "Pixel" },
            { "ToUnit", "mm" },
            { "Scale", 0.01 },
            { "UseCalibration", true }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Value", 50.0 },
            { "PixelSize", "Infinity" }
        });

        Assert.False(result.IsSuccess);
        Assert.Contains("PixelSize", result.ErrorMessage!);
    }

    [Fact]
    public async Task ExecuteAsync_BoundarySmallScale_ShouldSucceed()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "Pixel" },
            { "ToUnit", "mm" },
            { "Scale", 1e-9 },
            { "UseCalibration", false }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Value", 2.0 } });

        Assert.True(result.IsSuccess);
        Assert.Equal(2e-9, Convert.ToDouble(result.OutputData!["Result"]), 12);
    }

    [Fact]
    public void ValidateParameters_WithInvalidUnit_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "meter" },
            { "ToUnit", "mm" }
        });

        var validation = _operator.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void ValidateParameters_WithNonFiniteScale_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "Pixel" },
            { "ToUnit", "mm" },
            { "Scale", "Infinity" }
        });

        var validation = _operator.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_MixedCasePorts_NormalizesAndSucceeds()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "Pixel" },
            { "ToUnit", "mm" },
            { "UseCalibration", true }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "value", 20.0 },
            { "pixelsize", 0.5 }
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(10.0, Convert.ToDouble(result.OutputData!["Result"]), 6);
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateCaseVariantPorts_ShouldFail()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "Pixel" },
            { "ToUnit", "mm" }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Value", 10.0 },
            { "value", 20.0 }
        });

        Assert.False(result.IsSuccess);
        Assert.Contains("Value", result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData("1,000")]
    [InlineData("$100")]
    public async Task ExecuteAsync_BoolOrDirtyValue_ShouldFail(object value)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "mm" },
            { "ToUnit", "um" }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Value", value } });

        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(0.0)]
    [InlineData(-0.1)]
    public async Task ExecuteAsync_UseCalibrationInvalidPixelSize_ShouldFail(object pixelSize)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "Pixel" },
            { "ToUnit", "mm" },
            { "UseCalibration", true }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Value", 10.0 },
            { "PixelSize", pixelSize }
        });

        Assert.False(result.IsSuccess);
        Assert.Contains("PixelSize", result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_OverflowResult_ShouldFail()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "Pixel" },
            { "ToUnit", "mm" },
            { "Scale", 1e300 }
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Value", 1e300 } });

        Assert.False(result.IsSuccess);
        Assert.Contains("finite", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_UseCalibrationFalse_IgnoresEmptyOrJsonNullPixelSizeAndUnwrapsJsonValue()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FromUnit", "mm" },
            { "ToUnit", "um" },
            { "UseCalibration", false }
        });

        using var nullDoc = JsonDocument.Parse("null");
        var resEmpty = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Value", JsonValue.Create(2.5)! },
            { "PixelSize", "" }
        });
        Assert.True(resEmpty.IsSuccess, resEmpty.ErrorMessage);
        Assert.Equal(2500.0, Convert.ToDouble(resEmpty.OutputData!["Result"]), 6);

        var resJsonNull = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Value", 3.0 },
            { "PixelSize", nullDoc.RootElement }
        });
        Assert.True(resJsonNull.IsSuccess, resJsonNull.ErrorMessage);
        Assert.Equal(3000.0, Convert.ToDouble(resJsonNull.OutputData!["Result"]), 6);
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("UnitConvert", OperatorType.UnitConvert, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }
}
