using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using FluentAssertions;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
public sealed class ExecutionFlowIdentityInvariantTests
{
    private static readonly Guid FixedOperatorId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid FixedInputPortId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid FixedOutputPortId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid FixedParameterId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly JsonSerializerOptions DecisionJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    // Note on independent boundaries intentionally excluded from this change:
    // 1) Duplicate JSON object keys in parameter payloads (e.g. {"a":1,"a":2}) throw
    //    ArgumentException in CloneElement (:589) / VisionValueObjects.cs (:173) ToDictionary.
    // 2) Non-finite overflow literals (e.g. 1e400 / -1e400) throw ArgumentException on the
    //    CloneFlow side because VisionValueObjects.cs (:163-167) lacks a double.IsFinite guard
    //    when re-serializing. They are verified separately below for non-throwing hash computation.
    public static TheoryData<string, string, bool> RegularRawJsonMatrix => new()
    {
        { "0.000001", "0.000001", true },
        { "1e-6", "1e-6", true },
        { "1e-7", "1e-7", true },
        { "1e-400", "1e-400", true },
        { "-1e-400", "-1e-400", true },
        { "1e21", "1e21", true },
        { "1.0", "1.0", true },
        { "1500.0", "1500.0", true },
        { "-0", "-0", true },
        { "-0.0", "-0.0", true },
        { "9223372036854775808", "9223372036854775808", true },
        { "9223372036854775807", "9223372036854775807", true },
        { "\"\\u0041\\u007a\\/\\u4e2d\\u6587\"", "0.000001", false },
        {
            "[0.000001,1e-6,1e-7,1e-400,1e21,1.0,1500.0,-0,-0.0,9223372036854775808,{\"z\":1500.0,\"a\":0.000001,\"escaped\":\"\\u0041\\/\\u4e2d\"}]",
            "1500.0",
            false
        },
        {
            "{\"z_list\":[0.000001,1e-6,1e-7,1e-400,1e21,1.0,1500.0,-0,-0.0,9223372036854775808],\"a_map\":{\"negFloatZero\":-0.0,\"negIntZero\":-0,\"wholeFloat\":1.0},\"\\u0062\\/key\":\"\\u0041\\u4e2d\\u6587\\/path\"}",
            "-0.0",
            false
        }
    };

    [Theory]
    [MemberData(nameof(RegularRawJsonMatrix))]
    public void CloneFlow_And_ExecutionSnapshot_Preserve_HashInvariants_For_RawJsonElementPayloads(
        string rawParameterJson,
        string rawDecisionThresholdJson,
        bool expectVerbatimValueJson)
    {
        var flow = CreateFlowWithRawJsonParameter(rawParameterJson, rawDecisionThresholdJson);
        var parameter = flow.Operators.Single().Parameters.Single();

        // Confirm raw un-normalized numeric JSON tokens remain untouched in Parameter.*Json prior
        // to hashing/cloning (guards against accidental CLR double/long pre-normalization).
        if (expectVerbatimValueJson)
        {
            parameter.ValueJson.Should().Be(rawParameterJson);
            parameter.DefaultValueJson.Should().Be(rawParameterJson);
            parameter.MinValueJson.Should().Be(rawParameterJson);
            parameter.MaxValueJson.Should().Be(rawParameterJson);
        }
        else
        {
            var expectedSerializedElement = JsonSerializer.Serialize(ParseClonedJsonElement(rawParameterJson));
            parameter.ValueJson.Should().Be(expectedSerializedElement);
        }

        parameter.OptionsJson.Should().NotBeNullOrWhiteSpace();

        var originalFlowHash = ExecutionFlowIdentity.ComputeFlowHash(flow);
        var originalDecisionHash = ExecutionFlowIdentity.ComputeDecisionConfigurationHash(flow.DecisionConfiguration);

        var clonedOnce = ExecutionFlowIdentity.CloneFlow(flow);
        var clonedTwice = ExecutionFlowIdentity.CloneFlow(clonedOnce);

        ExecutionFlowIdentity.ComputeFlowHash(clonedOnce).Should().Be(originalFlowHash);
        ExecutionFlowIdentity.ComputeFlowHash(clonedTwice).Should().Be(originalFlowHash);

        ExecutionFlowIdentity.ComputeDecisionConfigurationHash(clonedOnce.DecisionConfiguration)
            .Should().Be(originalDecisionHash);
        ExecutionFlowIdentity.ComputeDecisionConfigurationHash(clonedTwice.DecisionConfiguration)
            .Should().Be(originalDecisionHash);

        var snapshot = new ExecutionSnapshot(
            Guid.NewGuid(),
            flow,
            persistenceRevision: 1,
            ExecutionSnapshotSource.Draft,
            ExecutionRunMode.Preview);

        snapshot.FlowHash.Should().Be(originalFlowHash);
        snapshot.DecisionConfigurationHash.Should().Be(originalDecisionHash);
    }

    [Theory]
    [InlineData("0.000001", "1E-06")]
    [InlineData("1e-6", "1E-06")]
    [InlineData("1e-7", "0.0000001")]
    [InlineData("1.0", "1")]
    [InlineData("1500.0", "1500")]
    [InlineData("-0", "0")]
    [InlineData("-0.0", "0")]
    [InlineData("1e-400", "0")]
    [InlineData("-1e-400", "-0")]
    [InlineData("1e21", "1E+21")]
    public void Equivalent_RawJsonNumericForms_Produce_Identical_Flow_And_Decision_Hashes(
        string rawLeftJson,
        string rawRightJson)
    {
        var leftFlow = CreateFlowWithRawJsonParameter(rawLeftJson, rawLeftJson);
        var rightFlow = CreateFlowWithRawJsonParameter(rawRightJson, rawRightJson);

        ExecutionFlowIdentity.ComputeFlowHash(leftFlow)
            .Should().Be(ExecutionFlowIdentity.ComputeFlowHash(rightFlow));
        ExecutionFlowIdentity.ComputeDecisionConfigurationHash(leftFlow.DecisionConfiguration)
            .Should().Be(ExecutionFlowIdentity.ComputeDecisionConfigurationHash(rightFlow.DecisionConfiguration));
    }

    [Fact]
    public void PersistedRawJsonColumns_WithEscapedStrings_And_Options_Preserve_HashInvariants_Across_Clone()
    {
        var flow = CreateFlowWithRawJsonParameter("0.000001", "1500.0");
        var parameter = flow.Operators.Single().Parameters.Single();

        // Simulate EF Core materializing verbatim un-normalized JSON strings (with \uXXXX, \/,
        // unsorted object keys, and non-canonical numbers) directly into Parameter.*Json columns.
        const string rawEscapedPayload =
            "{\"\\u0062\\/slash\":[\"\\u0041\\/\\u4e2d\\u6587\",0.000001,-0,-0.0,1500.0],\"a\":1e-6}";
        const string rawOptionsPayload =
            "[{\"Value\":\"0.000001\\/mode\",\"Label\":\"\\u0041\\/\\u6863\\u4f4d\"}]";

        SetPrivateProperty(parameter, nameof(Parameter.ValueJson), rawEscapedPayload);
        SetPrivateProperty(parameter, nameof(Parameter.DefaultValueJson), rawEscapedPayload);
        SetPrivateProperty(parameter, nameof(Parameter.MinValueJson), "0.000001");
        SetPrivateProperty(parameter, nameof(Parameter.MaxValueJson), "1500.0");
        SetPrivateProperty(parameter, nameof(Parameter.OptionsJson), rawOptionsPayload);

        var originalHash = ExecutionFlowIdentity.ComputeFlowHash(flow);
        var clonedOnce = ExecutionFlowIdentity.CloneFlow(flow);
        var clonedTwice = ExecutionFlowIdentity.CloneFlow(clonedOnce);

        ExecutionFlowIdentity.ComputeFlowHash(clonedOnce).Should().Be(originalHash);
        ExecutionFlowIdentity.ComputeFlowHash(clonedTwice).Should().Be(originalHash);
    }

    [Theory]
    [InlineData("1e400")]
    [InlineData("-1e400")]
    [InlineData("[1e400,-1e400]")]
    [InlineData("{\"upper\":1e400,\"lower\":-1e400}")]
    public void ComputeFlowHash_And_ComputeDecisionConfigurationHash_DoNotThrow_On_OverflowNumbers(
        string rawOverflowJson)
    {
        // Only assert non-throwing hash computation here. Do NOT invoke CloneFlow(flow) or
        // construct ExecutionSnapshot on 1e400 / -1e400: VisionValueObjects.cs (:163-167)
        // deserializes overflow tokens to +/-Infinity without a double.IsFinite guard, so
        // CloneFlow re-serialization throws ArgumentException (pre-existing independent defect,
        // not a regression of CanonicalizeJson).
        var flow = CreateFlowWithRawJsonParameter(rawOverflowJson, rawDecisionThresholdJson: "0.000001");
        flow.Operators.Single().Parameters.Single().ValueJson.Should().Be(rawOverflowJson);

        string? flowHash = null;
        string? decisionHash = null;

        var computeAct = () =>
        {
            flowHash = ExecutionFlowIdentity.ComputeFlowHash(flow);
            decisionHash = ExecutionFlowIdentity.ComputeDecisionConfigurationHash(flow.DecisionConfiguration);
        };

        computeAct.Should().NotThrow();
        flowHash.Should().NotBeNullOrWhiteSpace().And.HaveLength(64);
        decisionHash.Should().NotBeNullOrWhiteSpace().And.HaveLength(64);
    }

    [Fact]
    public void OverflowFallback_Preserves_SignDistinction_Between_Positive_And_Negative_OverflowRawText()
    {
        var positiveOverflowFlow = CreateFlowWithRawJsonParameter("1e400", "1.0");
        var negativeOverflowFlow = CreateFlowWithRawJsonParameter("-1e400", "1.0");

        ExecutionFlowIdentity.ComputeFlowHash(positiveOverflowFlow)
            .Should().NotBe(ExecutionFlowIdentity.ComputeFlowHash(negativeOverflowFlow));
    }

    private static OperatorFlow CreateFlowWithRawJsonParameter(
        string rawParameterJson,
        string rawDecisionThresholdJson)
    {
        var flow = new OperatorFlow("canonical-json-invariant")
        {
            DecisionConfiguration = ParseDecisionConfiguration(rawDecisionThresholdJson)
        };

        var op = new Operator(FixedOperatorId, "threshold", OperatorType.Thresholding, 10, 20);
        op.LoadInputPort(FixedInputPortId, "Image", PortDataType.Image, isRequired: true);
        op.LoadOutputPort(FixedOutputPortId, "Score", PortDataType.Float);

        var rawElement = ParseClonedJsonElement(rawParameterJson);
        var options = new List<ParameterOption>
        {
            new() { Label = "SubMicro/档位A", Value = "0.000001" },
            new() { Label = "Slash/中文B", Value = "A/B-\u4e2d\u6587" }
        };

        var parameter = new Parameter(
            FixedParameterId,
            "Threshold",
            "Threshold",
            "Raw JSON canonicalization invariant test parameter",
            "json",
            defaultValue: rawElement,
            minValue: ParseClonedJsonElement(rawParameterJson),
            maxValue: ParseClonedJsonElement(rawParameterJson),
            isRequired: true,
            options: options);
        parameter.SetValue(ParseClonedJsonElement(rawParameterJson));

        op.AddParameter(parameter);
        flow.AddOperator(op);
        return flow;
    }

    private static void SetPrivateProperty(Parameter target, string propertyName, string value)
    {
        var property = typeof(Parameter).GetProperty(
            propertyName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Property '{propertyName}' not found.");
        property.SetValue(target, value);
    }

    private static JsonElement ParseClonedJsonElement(string rawJson)
    {
        using var document = JsonDocument.Parse(rawJson);
        return document.RootElement.Clone();
    }

    private static DecisionConfiguration ParseDecisionConfiguration(string rawThresholdJson)
    {
        var decisionJson = $$"""
            {
              "finalDecisionBinding": {
                "sourceOperatorId": "{{FixedOperatorId}}",
                "sourceOutputPortId": "{{FixedOutputPortId}}",
                "sourceOutputName": "Score",
                "dataType": "Float",
                "rule": "NumericComparison",
                "trueMeansOk": true,
                "comparator": "GreaterThanOrEqual",
                "threshold": {{rawThresholdJson}}
              },
              "missingDecisionPolicy": "Undetermined"
            }
            """;

        return JsonSerializer.Deserialize<DecisionConfiguration>(decisionJson, DecisionJsonOptions)
            ?? throw new InvalidOperationException("Failed to deserialize DecisionConfiguration from raw JSON.");
    }
}
