// ResultOutputCoreTests.cs
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ResultOutputCoreTests
{
    [Fact]
    public void OperatorMeta_Version_ShouldBe_1_1_0()
    {
        var meta = typeof(ResultOutputOperator).GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
    }

    [Fact]
    public void TryParseParameters_Defaults_ShouldBeValid()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);

        var ok = ResultOutputCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        parameters.Format.Should().Be("JSON");
        parameters.SaveToFile.Should().BeFalse();
        parameters.MaxFormattedCollectionItems.Should().Be(256);
    }

    [Theory]
    [InlineData("json", "JSON")]
    [InlineData("CSV", "CSV")]
    [InlineData(" text ", "Text")]
    public void TryParseParameters_ValidFormats_ShouldCanonicalize(string raw, string expected)
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", raw, "string"));

        var ok = ResultOutputCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        parameters.Format.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("XML")]
    [InlineData("YAML")]
    public void TryParseParameters_InvalidFormat_ShouldFail(string raw)
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", raw, "string"));

        var ok = ResultOutputCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("yes")]
    [InlineData("1")]
    public void TryParseParameters_InvalidBoolSaveToFile_ShouldFail(string raw)
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SaveToFile", raw, "bool"));

        var ok = ResultOutputCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10001)]
    public void TryParseParameters_OutOfRangeMaxItems_ShouldFail(int raw)
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MaxFormattedCollectionItems", raw, "int"));

        var ok = ResultOutputCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12.5")]
    [InlineData("abc")]
    public void TryParseParameters_InvalidStringMaxItems_ShouldFail(string raw)
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MaxFormattedCollectionItems", raw, "int"));

        var ok = ResultOutputCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryParseParameters_JsonElementValues_ShouldParseStrictly()
    {
        using var doc = JsonDocument.Parse("""{"Format":"csv","SaveToFile":true,"MaxFormattedCollectionItems":12}""");
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", doc.RootElement.GetProperty("Format").Clone(), "string"));
        op.AddParameter(TestHelpers.CreateParameter("SaveToFile", doc.RootElement.GetProperty("SaveToFile").Clone(), "bool"));
        op.AddParameter(TestHelpers.CreateParameter("MaxFormattedCollectionItems", doc.RootElement.GetProperty("MaxFormattedCollectionItems").Clone(), "int"));

        var ok = ResultOutputCore.TryParseParameters(op, out var parameters, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        parameters.Format.Should().Be("CSV");
        parameters.SaveToFile.Should().BeTrue();
        parameters.MaxFormattedCollectionItems.Should().Be(12);
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeDeclaredPorts_AndPreserveDynamicKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["result"] = "OK",
            ["tExT"] = "hello",
            ["data"] = 42,
            ["image"] = "img-placeholder",
            ["customMetric"] = 99.5,
            ["LineScore"] = 0.88
        };

        var ok = ResultOutputCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        inputs.Should().ContainKey("Result").WhoseValue.Should().Be("OK");
        inputs.Should().ContainKey("Text").WhoseValue.Should().Be("hello");
        inputs.Should().ContainKey("Data").WhoseValue.Should().Be(42);
        inputs.Should().ContainKey("Image").WhoseValue.Should().Be("img-placeholder");
        inputs.Should().ContainKey("customMetric").WhoseValue.Should().Be(99.5);
        inputs.Should().ContainKey("LineScore").WhoseValue.Should().Be(0.88);
        inputs.Should().NotContainKey("result");
        inputs.Should().NotContainKey("tExT");
        inputs.Should().NotContainKey("data");
        inputs.Should().NotContainKey("image");
    }

    [Fact]
    public void TryNormalizeInputPorts_DuplicateCaseInsensitiveDeclaredPort_ShouldFail()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Result"] = "OK",
            ["result"] = "NG"
        };

        var ok = ResultOutputCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Result");
    }

    [Fact]
    public void NormalizeForExport_DeepNesting_ShouldStopAtMaxDepth()
    {
        object current = "leaf";
        for (var i = 0; i < ResultOutputCore.MaxExportNormalizationDepth + 5; i++)
        {
            current = new Dictionary<string, object> { ["nested"] = current };
        }

        var normalized = ResultOutputCore.NormalizeForExport(current, 10);
        var json = JsonSerializer.Serialize(normalized);
        json.Should().Contain("System.Collections.Generic.Dictionary");
    }

    [Fact]
    public void NormalizeForExport_CircularDictionary_ShouldBreakCycleSafely()
    {
        var dict = new Dictionary<string, object> { ["name"] = "root" };
        dict["self"] = dict;

        var normalized = ResultOutputCore.NormalizeForExport(dict, 10)
            .Should().BeOfType<Dictionary<string, object?>>().Subject;

        normalized["name"].Should().Be("root");
        normalized["self"].Should().Be("[CircularReference]");
    }

    [Fact]
    public void NormalizeForExport_LargeCollection_ShouldTruncateWithCounts()
    {
        var items = Enumerable.Range(0, 10).ToList();
        var normalized = ResultOutputCore.NormalizeForExport(items, maxFormattedCollectionItems: 4)
            .Should().BeOfType<Dictionary<string, object?>>().Subject;

        normalized["Truncated"].Should().Be(true);
        normalized["TotalCount"].Should().Be(10);
        normalized["OmittedCount"].Should().Be(6);
        normalized["Items"].Should().BeOfType<List<object?>>().Subject.Should().HaveCount(4);
    }

    [Fact]
    public void NormalizeForExport_UnboundedLazyEnumerable_ShouldStopAfterLimitWithoutHanging()
    {
        var enumeratedCount = 0;
        IEnumerable<int> InfiniteSequence()
        {
            while (true)
            {
                enumeratedCount++;
                if (enumeratedCount > 10)
                {
                    throw new InvalidOperationException("Enumeration did not stop at the export limit.");
                }

                yield return enumeratedCount;
            }
        }

        var normalized = ResultOutputCore.NormalizeForExport(InfiniteSequence(), maxFormattedCollectionItems: 4)
            .Should().BeOfType<Dictionary<string, object?>>().Subject;

        enumeratedCount.Should().Be(5);
        normalized["Truncated"].Should().Be(true);
        normalized["Items"].Should().BeOfType<List<object?>>().Subject.Should().Equal(1, 2, 3, 4);
        normalized.Should().NotContainKey("TotalCount");
    }

    [Fact]
    public void BuildFormattedOutput_Csv_ShouldNeutralizeFormulaInjection()
    {
        var output = new Dictionary<string, object>
        {
            ["Result"] = "=CMD|'/C calc'!A0",
            ["Data"] = "+1+1"
        };

        var csv = ResultOutputCore.BuildFormattedOutput(output, "CSV", 16);

        csv.Should().StartWith("Key,Value");
        csv.Should().Contain("'=CMD");
        csv.Should().Contain("'+1+1");
    }

    [Fact]
    public void BuildFormattedOutput_Text_WhenTextInputPresent_ShouldReturnTextDirectly()
    {
        var output = new Dictionary<string, object>
        {
            ["Text"] = "DIRECT-TEXT",
            ["Result"] = "IGNORED"
        };

        var text = ResultOutputCore.BuildFormattedOutput(output, "Text", 16);

        text.Should().Be("DIRECT-TEXT");
    }

    [Fact]
    public void BuildFormattedOutput_Json_NonFiniteNumbers_ShouldSerializeSafely()
    {
        var output = new Dictionary<string, object>
        {
            ["NaNVal"] = double.NaN,
            ["InfVal"] = double.PositiveInfinity,
            ["NegInfVal"] = float.NegativeInfinity
        };

        var json = ResultOutputCore.BuildFormattedOutput(output, "JSON", 16);
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("NaNVal").GetString().Should().Be("NaN");
        doc.RootElement.GetProperty("InfVal").GetString().Should().Be("Infinity");
        doc.RootElement.GetProperty("NegInfVal").GetString().Should().Be("-Infinity");
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclare28Variants_WithZeroUnknown()
    {
        var provider = new ResultOutputImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.ResultOutput, ["Image"], OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
        allowed.Should().HaveCount(15);
        allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v => v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite && v.FailureCode == "IMAGE_NONFINITE_INPUT");

        var rejected2Ch = contract.Variants.Where(v => v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S")).ToList();
        rejected2Ch.Should().HaveCount(5);
        rejected2Ch.Should().OnlyContain(v => v.Admission == ImageContractAdmission.Rejected && v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        var rejectedDepths = contract.Variants.Where(v => v.Depth is "CV_8S" or "CV_32S").ToList();
        rejectedDepths.Should().HaveCount(8);
        rejectedDepths.Should().OnlyContain(v => v.Admission == ImageContractAdmission.Rejected && v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }
}
