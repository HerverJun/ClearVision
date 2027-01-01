using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class StringFormatOperatorBatch13Tests
{
    private readonly StringFormatOperator _operator = new(NullLogger<StringFormatOperator>.Instance);

    [Fact]
    public async Task ExecuteAsync_MixedCasePortsAndInjectedParameters_NormalizesAndIgnoresExtraKeys()
    {
        var op = new Operator("fmt", OperatorType.StringFormat, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "Join", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Separator", "-", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["arg1"] = "OK",
            ["ARG2"] = 123,
            ["Mode"] = "Join",
            ["Separator"] = "-",
            ["Template"] = "ignored"
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("OK-123", result.OutputData!["Result"]);
        Assert.Equal(6, result.OutputData["Length"]);
        Assert.Equal(false, result.OutputData["IsEmpty"]);
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateCaseVariantPorts_ReturnsFailure()
    {
        var op = new Operator("fmt", OperatorType.StringFormat, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "Join", "enum"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Arg1"] = "A",
            ["arg1"] = "B"
        });

        Assert.False(result.IsSuccess);
        Assert.Contains("Arg1", result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_DateModeWithInvalidDateFormat_ReturnsFailure()
    {
        var op = new Operator("fmt", OperatorType.StringFormat, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "Date", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("DateFormat", "Q", "string"));

        Assert.False(_operator.ValidateParameters(op).IsValid);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());

        Assert.False(result.IsSuccess);
        Assert.Contains("DateFormat", result.ErrorMessage!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public async Task ExecuteAsync_UnderCommaDecimalCulture_FormatsNumbersWithInvariantCulture(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(cultureName);
            var op = new Operator("fmt", OperatorType.StringFormat, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Mode", "Template", "enum"));
            op.AddParameter(TestHelpers.CreateParameter("Template", "X={0}, Y={Arg2}", "string"));

            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Arg1"] = 1.25,
                ["Arg2"] = 2.5f
            });

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal("X=1.25, Y=2.5", result.OutputData!["Result"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public async Task ExecuteAsync_FourArgsAndNumericFormatSpecifiers_FormatsCorrectlyAndRejectsInvalidSpecifier()
    {
        var op = new Operator("fmt", OperatorType.StringFormat, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "Template", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Template", "{0:F3},{1:0.00},{2},{Arg4:F1}", "string"));

        var ok = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Arg1"] = 12.3456,
            ["Arg2"] = 7.5,
            ["Arg3"] = "OK",
            ["Arg4"] = 99.94
        });

        Assert.True(ok.IsSuccess, ok.ErrorMessage);
        Assert.Equal("12.346,7.50,OK,99.9", ok.OutputData!["Result"]);

        op.Parameters.Single(p => p.Name == "Template").SetValue("{0:Z}");
        var badFmt = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Arg1"] = 1.5 });
        Assert.False(badFmt.IsSuccess);
        Assert.Contains("Z", badFmt.ErrorMessage!, StringComparison.Ordinal);

        op.Parameters.Single(p => p.Name == "Mode").SetValue("Join");
        op.AddParameter(TestHelpers.CreateParameter("Separator", "|", "string"));
        var join = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Arg1"] = "A",
            ["Arg2"] = "B",
            ["Arg3"] = "C",
            ["Arg4"] = "D"
        });
        Assert.True(join.IsSuccess, join.ErrorMessage);
        Assert.Equal("A|B|C|D", join.OutputData!["Result"]);
    }
}
