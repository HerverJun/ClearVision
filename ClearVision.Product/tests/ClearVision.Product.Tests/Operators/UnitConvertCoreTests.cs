using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform")]
public class UnitConvertCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_MixedCasePorts_NormalizesInPlaceAndPreservesExtraKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["value"] = 10.0,
            ["pixelsize"] = 0.05,
            ["Scale"] = 1.0
        };

        var ok = UnitConvertCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.Equal(10.0, inputs["Value"]);
        Assert.Equal(0.05, inputs["PixelSize"]);
        Assert.Equal(1.0, inputs["Scale"]);
        Assert.False(inputs.ContainsKey("value"));
        Assert.False(inputs.ContainsKey("pixelsize"));
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseVariants_ReturnsFailure()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Value"] = 1.0,
            ["value"] = 2.0
        };

        var ok = UnitConvertCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("Value", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData("1,000")]
    [InlineData("$10")]
    public void TryConvertStrictDouble_RejectsBoolAndDirtyStrings(object raw)
    {
        Assert.False(UnitConvertCore.TryConvertStrictDouble(raw, out _));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1,5")]
    public void ValidateParameters_InvalidScale_ReturnsInvalid(string scale)
    {
        var op = new Operator("UnitConvert", OperatorType.UnitConvert, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Scale", "Scale", "", "string", scale));

        Assert.False(UnitConvertCore.ValidateParameters(op).IsValid);
    }

    [Fact]
    public void TryConvert_OverflowMultiplication_ReturnsFailure()
    {
        var parameters = new UnitConvertParameters("pixel", "mm", 1e300, false);

        var ok = UnitConvertCore.TryConvert(1e300, parameters, false, 0.0, out _, out var error);

        Assert.False(ok);
        Assert.Contains("finite", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void TryConvertStrictDouble_UnderCommaDecimalCulture_UsesInvariantCulture(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(cultureName);

            Assert.True(UnitConvertCore.TryConvertStrictDouble("3.5", out var value));
            Assert.Equal(3.5, value, 12);
            Assert.False(UnitConvertCore.TryConvertStrictDouble("3,5", out _));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }
}
