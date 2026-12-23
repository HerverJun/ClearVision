using System.Text.Json.Nodes;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform", Suites = "DataProcessingPhase1;DataProcessingPhase2")]
public class JsonExtractorCoreTests
{
    [Fact]
    public void TryNormalizeInputPorts_CaseInsensitiveAndDuplicateRejected()
    {
        var validInputs = new Dictionary<string, object> { ["json"] = "{}" };
        Assert.True(JsonExtractorCore.TryNormalizeInputPorts(validInputs, out var error), error);
        Assert.True(validInputs.ContainsKey("Json"));
        Assert.False(validInputs.ContainsKey("json"));

        var dupInputs = new Dictionary<string, object> { ["Json"] = "{}", ["json"] = "{}" };
        Assert.False(JsonExtractorCore.TryNormalizeInputPorts(dupInputs, out var dupError));
        Assert.Contains("Json", dupError);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("$.items[0")]
    [InlineData("$.items[]")]
    [InlineData("$.items[abc]")]
    [InlineData("$.items[-1]")]
    [InlineData("$.items[1,000]")]
    [InlineData("$.items[ 0 ]")]
    [InlineData("$.a..b")]
    [InlineData("$.a.")]
    [InlineData("$.")]
    [InlineData("$['unclosed]")]
    [InlineData("$.a]")]
    [InlineData("$foo")]
    public void TryParseJsonPath_MalformedPaths_ReturnFalse(string path)
    {
        Assert.False(JsonExtractorCore.TryParseJsonPath(path, out _, out _));
    }

    [Fact]
    public void TryParseJsonPath_QuotedEscapedKeyAndNestedArray_ExtractsCorrectly()
    {
        var root = JsonNode.Parse("""{"a.b": {"matrix": [[10, 20], [30, 40]]}, "it's": "ok"}""")!;

        Assert.True(JsonExtractorCore.TryParseJsonPath("$['a.b'].matrix[1][0]", out var segs1, out var err1), err1);
        Assert.Equal("30", JsonExtractorCore.ExtractValue(root, segs1)?.ToString());

        Assert.True(JsonExtractorCore.TryParseJsonPath("$['it\\'s']", out var segs2, out var err2), err2);
        Assert.Equal("ok", JsonExtractorCore.ExtractValue(root, segs2)?.ToString());
    }

    [Theory]
    [InlineData("1,000", "Double")]
    [InlineData("1,000", "Float")]
    [InlineData("NaN", "Double")]
    [InlineData("Infinity", "Float")]
    [InlineData("3.5", "Integer")]
    [InlineData("true", "Integer")]
    [InlineData("true", "Double")]
    public void TryConvertToOutputType_StrictRejections(string raw, string outputType)
    {
        Assert.False(JsonExtractorCore.TryConvertToOutputType(raw, outputType, out _));
    }

    [Fact]
    public void TryConvertToOutputType_JsonBoolToNumeric_ReturnsFalse()
    {
        var node = JsonNode.Parse("""{"flag": true}""")!["flag"];
        Assert.False(JsonExtractorCore.TryConvertToOutputType(node, "Integer", out _));
        Assert.False(JsonExtractorCore.TryConvertToOutputType(node, "Double", out _));
        Assert.False(JsonExtractorCore.TryConvertToOutputType(node, "Float", out _));
    }
}
