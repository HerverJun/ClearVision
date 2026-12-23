using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class StringFormatCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_DeclaredArgsOnly_PreservesInjectedParameters()
    {
        var inputs = new Dictionary<string, object>
        {
            ["arg1"] = "A",
            ["ARG2"] = "B",
            ["Template"] = "polluted",
            ["Mode"] = "Join",
            ["Separator"] = "|"
        };

        var ok = StringFormatCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.True(ok, error);
        Assert.Equal("A", inputs["Arg1"]);
        Assert.Equal("B", inputs["Arg2"]);
        Assert.False(inputs.ContainsKey("arg1"));
        Assert.False(inputs.ContainsKey("ARG2"));
        Assert.Equal("polluted", inputs["Template"]);
        Assert.Equal("Join", inputs["Mode"]);
        Assert.Equal("|", inputs["Separator"]);
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateArgKey_ReturnsFailure()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Arg1"] = "A",
            ["arg1"] = "B"
        };

        var ok = StringFormatCore.TryNormalizeInputPorts(inputs, out var error);

        Assert.False(ok);
        Assert.Contains("Arg1", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void TryFormat_NumericValuesUnderCommaDecimalCulture_UsesInvariantCulture(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(cultureName);
            var inputs = new Dictionary<string, object>
            {
                ["Arg1"] = 12.5,
                ["Arg2"] = 3.25f
            };
            var templateParams = new StringFormatParameters("template", "{0}/{1}", "", StringFormatCore.DefaultDateFormat);
            var joinParams = new StringFormatParameters("join", "", ";", StringFormatCore.DefaultDateFormat);

            Assert.True(StringFormatCore.TryFormat(templateParams, inputs, DateTime.UnixEpoch, out var tplResult, out _));
            Assert.Equal("12.5/3.25", tplResult);

            Assert.True(StringFormatCore.TryFormat(joinParams, inputs, DateTime.UnixEpoch, out var joinResult, out _));
            Assert.Equal("12.5;3.25", joinResult);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void ValidateParameters_DateModeWithInvalidDateFormat_ReturnsInvalid()
    {
        var op = new Operator("fmt", OperatorType.StringFormat, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "Mode", "Mode", "", "string", "Date"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "DateFormat", "DateFormat", "", "string", "Q"));

        var validation = StringFormatCore.ValidateParameters(op);

        Assert.False(validation.IsValid);
        Assert.Contains("DateFormat", string.Join("; ", validation.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void TryFormat_DateModeWithInvalidDateFormat_ReturnsFailure()
    {
        var parameters = new StringFormatParameters("date", "", "", "Q");

        var ok = StringFormatCore.TryFormat(parameters, new Dictionary<string, object>(), DateTime.UnixEpoch, out _, out var error);

        Assert.False(ok);
        Assert.Contains("DateFormat", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TryFormat_JsonScalarsAndTemplateInjectionGuard_HandledCorrectly()
    {
        using var nullDoc = JsonDocument.Parse("null");
        var jsonBool = JsonNode.Parse("""{"flag": true}""")!["flag"]!;
        var inputs = new Dictionary<string, object>
        {
            ["Arg1"] = jsonBool,
            ["Arg2"] = nullDoc.RootElement
        };
        var joinParams = new StringFormatParameters("join", "", "|", StringFormatCore.DefaultDateFormat);
        Assert.True(StringFormatCore.TryFormat(joinParams, inputs, DateTime.UnixEpoch, out var joined, out var err), err);
        Assert.Equal("True|", joined);

        var injectionInputs = new Dictionary<string, object>
        {
            ["Arg1"] = "{1}",
            ["Arg2"] = "SECRET"
        };
        var tplParams = new StringFormatParameters("template", "{0}-{1}", "", StringFormatCore.DefaultDateFormat);
        Assert.True(StringFormatCore.TryFormat(tplParams, injectionInputs, DateTime.UnixEpoch, out var formatted, out _));
        Assert.Equal("{1}-SECRET", formatted);
    }
}
