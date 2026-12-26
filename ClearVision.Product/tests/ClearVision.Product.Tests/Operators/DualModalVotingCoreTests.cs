using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class DualModalVotingCoreTests
{
    private static Operator CreateOperator(params (string Name, object? Value, string DataType)[] parameters)
    {
        var op = new Operator("DualModalVoting", OperatorType.DualModalVoting, 0, 0);
        foreach (var (name, value, dataType) in parameters)
        {
            op.AddParameter(TestHelpers.CreateParameter(name, value!, dataType));
        }

        return op;
    }

    [Fact]
    public void TryResolveParameters_WithDefaults_ShouldReturnWeightedAverageDefaults()
    {
        var op = CreateOperator();

        var ok = DualModalVotingCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.Strategy.Should().Be(DualModalVotingStrategy.WeightedAverage);
        parameters.DlWeight.Should().BeApproximately(0.6, 1e-12);
        parameters.TraditionalWeight.Should().BeApproximately(0.4, 1e-12);
        parameters.ConfidenceThreshold.Should().BeApproximately(0.5, 1e-12);
        parameters.OkOutputValue.Should().Be("1");
        parameters.NgOutputValue.Should().Be("0");
    }

    [Theory]
    [InlineData("WeightedAverage", DualModalVotingStrategy.WeightedAverage)]
    [InlineData("weightedaverage", DualModalVotingStrategy.WeightedAverage)]
    [InlineData(" Unanimous ", DualModalVotingStrategy.Unanimous)]
    [InlineData("MAJORITY", DualModalVotingStrategy.Majority)]
    [InlineData("prioritizedeeplearning", DualModalVotingStrategy.PrioritizeDeepLearning)]
    [InlineData("PrioritizeTraditional", DualModalVotingStrategy.PrioritizeTraditional)]
    public void TryResolveParameters_WithValidStrategyCaseInsensitive_ShouldSucceed(
        string strategyText,
        DualModalVotingStrategy expected)
    {
        var op = CreateOperator(("VotingStrategy", strategyText, "string"));

        var ok = DualModalVotingCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.Strategy.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("InvalidStrategy")]
    [InlineData("Average")]
    [InlineData(null)]
    [InlineData(123)]
    [InlineData(true)]
    public void TryResolveParameters_WithInvalidStrategy_ShouldFailClosed(object? rawStrategy)
    {
        var op = CreateOperator(("VotingStrategy", rawStrategy, "string"));

        var ok = DualModalVotingCore.TryResolveParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("VotingStrategy must be one of:");
    }

    [Fact]
    public void TryResolveParameters_WithWeightedAverageZeroWeights_ShouldReturnExpectedMessage()
    {
        var op = CreateOperator(
            ("VotingStrategy", "WeightedAverage", "string"),
            ("DLWeight", 0.0, "double"),
            ("TraditionalWeight", 0.0, "double"));

        var ok = DualModalVotingCore.TryResolveParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("DLWeight + TraditionalWeight > 0");
    }

    [Theory]
    [InlineData(0.9, 0.9)]
    [InlineData(0.2, 0.2)]
    [InlineData(0.6, 0.42)]
    [InlineData(0.5, 0.48)]
    public void TryResolveParameters_WithUnbalancedWeightsInWeightedAverage_ShouldFail(double dlWeight, double tradWeight)
    {
        var op = CreateOperator(
            ("VotingStrategy", "WeightedAverage", "string"),
            ("DLWeight", dlWeight, "double"),
            ("TraditionalWeight", tradWeight, "double"));

        var ok = DualModalVotingCore.TryResolveParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("approximately 1.0");
    }

    [Theory]
    [InlineData("DLWeight", -0.1)]
    [InlineData("DLWeight", 1.1)]
    [InlineData("TraditionalWeight", -0.01)]
    [InlineData("TraditionalWeight", 1.5)]
    [InlineData("ConfidenceThreshold", -0.1)]
    [InlineData("ConfidenceThreshold", 1.01)]
    public void TryResolveParameters_WithOutOfRangeNumericInWeightedAverage_ShouldFail(string name, double value)
    {
        var op = CreateOperator(
            ("VotingStrategy", "WeightedAverage", "string"),
            (name, value, "double"));

        var ok = DualModalVotingCore.TryResolveParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain(name);
    }

    [Theory]
    [InlineData("ConfidenceThreshold", "NaN")]
    [InlineData("DLWeight", "Infinity")]
    [InlineData("TraditionalWeight", "-Infinity")]
    [InlineData("DLWeight", "1,000")]
    [InlineData("DLWeight", "0,5")]
    [InlineData("TraditionalWeight", true)]
    [InlineData("ConfidenceThreshold", false)]
    [InlineData("DLWeight", "not-a-number")]
    public void TryResolveParameters_WithNonFiniteOrThousandsSeparatorOrBoolOrMalformedNumeric_ShouldFail(string name, object value)
    {
        var op = CreateOperator(
            ("VotingStrategy", "WeightedAverage", "string"),
            (name, value, "double"));

        var ok = DualModalVotingCore.TryResolveParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain(name);
    }

    [Theory]
    [InlineData("Unanimous")]
    [InlineData("Majority")]
    [InlineData("PrioritizeDeepLearning")]
    [InlineData("PrioritizeTraditional")]
    public void TryResolveParameters_NonWeightedStrategies_ShouldPhysicallyIsolateWeightsAndThreshold(string strategy)
    {
        var op = CreateOperator(
            ("VotingStrategy", strategy, "string"),
            ("DLWeight", 0.9, "double"),
            ("TraditionalWeight", "bad-value", "double"),
            ("ConfidenceThreshold", 99.0, "double"));

        var ok = DualModalVotingCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.Strategy.ToString().Should().Be(strategy);
    }

    [Fact]
    public void TryResolveParameters_WithJsonElementValues_ShouldParseCorrectly()
    {
        using var doc = JsonDocument.Parse("""
            {"strategy":"WeightedAverage","dl":0.7,"tr":0.3,"th":0.6,"ok":"PASS","ng":99}
            """);
        var root = doc.RootElement;
        var op = CreateOperator(
            ("VotingStrategy", root.GetProperty("strategy").Clone(), "string"),
            ("DLWeight", root.GetProperty("dl").Clone(), "double"),
            ("TraditionalWeight", root.GetProperty("tr").Clone(), "double"),
            ("ConfidenceThreshold", root.GetProperty("th").Clone(), "double"),
            ("OkOutputValue", root.GetProperty("ok").Clone(), "string"),
            ("NgOutputValue", root.GetProperty("ng").Clone(), "string"));

        var ok = DualModalVotingCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.DlWeight.Should().BeApproximately(0.7, 1e-12);
        parameters.TraditionalWeight.Should().BeApproximately(0.3, 1e-12);
        parameters.ConfidenceThreshold.Should().BeApproximately(0.6, 1e-12);
        parameters.OkOutputValue.Should().Be("PASS");
        parameters.NgOutputValue.Should().Be("99");
    }

    [Fact]
    public void TryResolveParameters_WithUnknownOrDuplicateParameter_ShouldFail()
    {
        var unknownOp = CreateOperator(("ExtraParam", 1, "int"));
        DualModalVotingCore.TryResolveParameters(unknownOp, out _, out var unknownError).Should().BeFalse();
        unknownError.Should().Contain("Unknown parameter");

        var duplicateOp = CreateOperator(
            ("DLWeight", 0.6, "double"),
            ("dlweight", 0.5, "double"));
        DualModalVotingCore.TryResolveParameters(duplicateOp, out _, out var dupError).Should().BeFalse();
        dupError.Should().Contain("Duplicate parameter");
    }

    [Fact]
    public void TryResolveParameters_WithNullOutputValue_ShouldFail()
    {
        var opOkNull = CreateOperator(("OkOutputValue", null, "string"));
        DualModalVotingCore.TryResolveParameters(opOkNull, out _, out var okErr).Should().BeFalse();
        okErr.Should().Contain("OkOutputValue");

        var opNgNull = CreateOperator(("NgOutputValue", null, "string"));
        DualModalVotingCore.TryResolveParameters(opNgNull, out _, out var ngErr).Should().BeFalse();
        ngErr.Should().Contain("NgOutputValue");
    }

    [Fact]
    public void TryResolveParameters_WithEmptyCustomOutputStrings_ShouldPreserveValues()
    {
        var op = CreateOperator(
            ("OkOutputValue", "", "string"),
            ("NgOutputValue", "NG_FAIL", "string"));

        var ok = DualModalVotingCore.TryResolveParameters(op, out var parameters, out var error);

        ok.Should().BeTrue(error);
        parameters.OkOutputValue.Should().Be("");
        parameters.NgOutputValue.Should().Be("NG_FAIL");
    }

    [Fact]
    public void TryNormalizeInputs_WithCaseInsensitiveKeys_ShouldSucceed()
    {
        var dl = DetectionResult.Success(true, 0.8);
        var trad = DetectionResult.Success(false, 0.7);
        var inputs = new Dictionary<string, object>
        {
            ["dlresult"] = dl,
            ["TRADITIONALRESULT"] = trad
        };

        var ok = DualModalVotingCore.TryNormalizeInputs(inputs, out var normalized, out var error);

        ok.Should().BeTrue(error);
        normalized.DlResult.Should().BeSameAs(dl);
        normalized.TraditionalResult.Should().BeSameAs(trad);
    }

    [Fact]
    public void TryNormalizeInputs_ShouldAllowFrameworkInjectedEntriesAndRejectDuplicatePorts()
    {
        var dl = DetectionResult.Success(true, 0.9);
        var trad = DetectionResult.Success(true, 0.8);
        var flowInjectedInputs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["DLResult"] = dl,
            ["TraditionalResult"] = trad,
            ["VotingStrategy"] = "WeightedAverage",
            ["DLWeight"] = 0.6,
            ["TraditionalWeight"] = 0.4,
            ["__spatial_context"] = "ctx"
        };
        DualModalVotingCore.TryNormalizeInputs(flowInjectedInputs, out var normalized, out var err).Should().BeTrue(err);
        normalized.DlResult.Should().BeSameAs(dl);
        normalized.TraditionalResult.Should().BeSameAs(trad);

        var duplicateInputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["DLResult"] = DetectionResult.Success(true, 0.9),
            ["dlresult"] = DetectionResult.Success(false, 0.8)
        };
        DualModalVotingCore.TryNormalizeInputs(duplicateInputs, out _, out var dupError).Should().BeFalse();
        dupError.Should().Contain("Duplicate input port");
    }

    [Fact]
    public void TryExecute_WithBothInputsMissing_ShouldFailWithExpectedMessage()
    {
        var parameters = new DualModalVotingParameters(DualModalVotingStrategy.WeightedAverage, 0.6, 0.4, 0.5, "1", "0");

        var ok = DualModalVotingCore.TryExecute(parameters, new DualModalVotingNormalizedInputs(null, null), out _, out var error);

        ok.Should().BeFalse();
        error.Should().Be("No valid detection result input was received.");
    }

    [Fact]
    public void TryExecute_WeightedAverage_SingleBranchMissing_UsesNeutralHalfProbability()
    {
        var parameters = new DualModalVotingParameters(DualModalVotingStrategy.WeightedAverage, 0.6, 0.4, 0.5, "OK", "NG");
        var inputs = new DualModalVotingNormalizedInputs(DetectionResult.Success(true, 0.9), null);

        var ok = DualModalVotingCore.TryExecute(parameters, inputs, out var decision, out var error);

        ok.Should().BeTrue(error);
        decision.IsOk.Should().BeTrue();
        // 0.9 * 0.6 + 0.5 * 0.4 = 0.74
        decision.Confidence.Should().BeApproximately(0.74, 1e-6);
        decision.JudgmentValue.Should().Be("OK");
    }

    [Fact]
    public void TryExecute_Unanimous_BothOk_UsesMinimumProbability()
    {
        var parameters = new DualModalVotingParameters(DualModalVotingStrategy.Unanimous, 0, 0, 0, "1", "0");
        var inputs = new DualModalVotingNormalizedInputs(
            DetectionResult.Success(true, 0.95),
            DetectionResult.Success(true, 0.72));

        var ok = DualModalVotingCore.TryExecute(parameters, inputs, out var decision, out var error);

        ok.Should().BeTrue(error);
        decision.IsOk.Should().BeTrue();
        decision.Confidence.Should().BeApproximately(0.72, 1e-6);
    }

    [Fact]
    public void TryExecute_Unanimous_OneNg_OutputsNgWithBucketConfidence()
    {
        var parameters = new DualModalVotingParameters(DualModalVotingStrategy.Unanimous, 0, 0, 0, "1", "0");
        var inputs = new DualModalVotingNormalizedInputs(
            DetectionResult.Success(true, 0.9),
            DetectionResult.Success(false, 0.3));

        var ok = DualModalVotingCore.TryExecute(parameters, inputs, out var decision, out var error);

        ok.Should().BeTrue(error);
        decision.IsOk.Should().BeFalse();
        // min(0.9, 1.0 - 0.3=0.7) = 0.7 -> NG confidence = 1 - 0.7 = 0.3
        decision.Confidence.Should().BeApproximately(0.3, 1e-6);
        decision.JudgmentValue.Should().Be("0");
    }

    [Fact]
    public void TryExecute_Majority_SameDecision_AveragesProbabilities()
    {
        var parameters = new DualModalVotingParameters(DualModalVotingStrategy.Majority, 0, 0, 0, "1", "0");
        var inputs = new DualModalVotingNormalizedInputs(
            DetectionResult.Success(false, 0.8),
            DetectionResult.Success(false, 0.6));

        var ok = DualModalVotingCore.TryExecute(parameters, inputs, out var decision, out var error);

        ok.Should().BeTrue(error);
        decision.IsOk.Should().BeFalse();
        // dlOk=0.2, tradOk=0.4 -> avg=0.3 -> NG conf = 0.7
        decision.Confidence.Should().BeApproximately(0.7, 1e-6);
    }

    [Fact]
    public void TryExecute_Majority_Disagree_PicksHigherConfidenceOrTieBreaksToDl()
    {
        var parameters = new DualModalVotingParameters(DualModalVotingStrategy.Majority, 0, 0, 0, "1", "0");

        // Traditional higher confidence -> Traditional wins
        var ok1 = DualModalVotingCore.TryExecute(
            parameters,
            new DualModalVotingNormalizedInputs(DetectionResult.Success(true, 0.6), DetectionResult.Success(false, 0.85)),
            out var decision1,
            out _);
        ok1.Should().BeTrue();
        decision1.IsOk.Should().BeFalse();
        decision1.Confidence.Should().BeApproximately(0.85, 1e-6);

        // Equal confidence -> DL wins tie-break
        var ok2 = DualModalVotingCore.TryExecute(
            parameters,
            new DualModalVotingNormalizedInputs(DetectionResult.Success(true, 0.8), DetectionResult.Success(false, 0.8)),
            out var decision2,
            out _);
        ok2.Should().BeTrue();
        decision2.IsOk.Should().BeTrue();
        decision2.Confidence.Should().BeApproximately(0.8, 1e-6);
    }

    [Fact]
    public void TryExecute_PrioritizeDeepLearning_And_PrioritizeTraditional_FollowSelectedBranch()
    {
        var dl = DetectionResult.Success(true, 0.66);
        var trad = DetectionResult.Success(false, 0.88);
        var inputs = new DualModalVotingNormalizedInputs(dl, trad);

        var pDl = new DualModalVotingParameters(DualModalVotingStrategy.PrioritizeDeepLearning, 0, 0, 0, "OK", "NG");
        DualModalVotingCore.TryExecute(pDl, inputs, out var dDl, out _).Should().BeTrue();
        dDl.IsOk.Should().BeTrue();
        dDl.Confidence.Should().BeApproximately(0.66, 1e-6);
        dDl.JudgmentValue.Should().Be("OK");

        var pTrad = new DualModalVotingParameters(DualModalVotingStrategy.PrioritizeTraditional, 0, 0, 0, "OK", "NG");
        DualModalVotingCore.TryExecute(pTrad, inputs, out var dTrad, out _).Should().BeTrue();
        dTrad.IsOk.Should().BeFalse();
        dTrad.Confidence.Should().BeApproximately(0.88, 1e-6);
        dTrad.JudgmentValue.Should().Be("NG");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void TryExecute_WithNonFiniteConfidenceInDetectionResult_ShouldFailClosed(double badConfidence)
    {
        var parameters = new DualModalVotingParameters(DualModalVotingStrategy.WeightedAverage, 0.6, 0.4, 0.5, "1", "0");

        var ok = DualModalVotingCore.TryExecute(
            parameters,
            new DualModalVotingNormalizedInputs(
                DetectionResult.Success(true, badConfidence),
                DetectionResult.Success(true, 0.8)),
            out _,
            out var error);

        ok.Should().BeFalse();
        error.Should().Contain("non-finite confidence");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void TryExecute_WithNonFiniteConfidenceInDictionary_ShouldFailClosed(object badConfidence)
    {
        var parameters = new DualModalVotingParameters(DualModalVotingStrategy.WeightedAverage, 0.6, 0.4, 0.5, "1", "0");
        var badDict = new Dictionary<string, object>
        {
            ["IsOk"] = true,
            ["Confidence"] = badConfidence
        };

        var ok = DualModalVotingCore.TryExecute(
            parameters,
            new DualModalVotingNormalizedInputs(
                DetectionResult.Success(true, 0.8),
                badDict),
            out _,
            out var error);

        ok.Should().BeFalse();
        error.Should().Contain("non-finite confidence");
    }

    [Fact]
    public void DualModalVotingOperator_ReflectionAudit_ShouldHaveSingleAtomicCnfRulesAndDependencies()
    {
        var type = typeof(DualModalVotingOperator);

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>().ToList();
        rules.Should().HaveCount(3);

        foreach (var paramName in new[] { "DLWeight", "TraditionalWeight", "ConfidenceThreshold" })
        {
            var paramRules = rules.Where(r => r.Parameter == paramName).ToList();
            paramRules.Should().ContainSingle($"parameter {paramName} must have exactly 1 atomic CNF rule");
            var rule = paramRules[0];
            rule.DisabledWhenAll.Should().Equal("VotingStrategy!=WeightedAverage");
            rule.HiddenWhenAll.Should().Equal("VotingStrategy!=WeightedAverage");
            rule.IgnoredWhenAll.Should().Equal("VotingStrategy!=WeightedAverage");
        }

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToList();
        deps.Should().Contain(d => d.DependencyType == typeof(DualModalVotingCore));
        deps.Should().Contain(d => d.SourcePath == "ClearVision.Product/src/ClearVision.Product.Core/Services/DetectionResultAdapter.cs");

        type.GetCustomAttributes<OperatorImageContractProviderAttribute>().Should().BeEmpty();
        type.GetCustomAttribute<OperatorMetaAttribute>()!.Version.Should().Be("1.1.0");
    }

    [Fact]
    public void TryExecute_WithBooleanInputsAndNestedNaNDetectionList_ShouldSupportBoolAndRejectNonFiniteConfidence()
    {
        var parameters = new DualModalVotingParameters(DualModalVotingStrategy.WeightedAverage, 0.6, 0.4, 0.5, "1", "0");

        // Native bool inputs must be accepted as documented
        DualModalVotingCore.TryExecute(parameters, new DualModalVotingNormalizedInputs(true, false), out var boolOutcome, out var boolErr)
            .Should().BeTrue(boolErr);
        boolOutcome.IsOk.Should().BeTrue();
        boolOutcome.Confidence.Should().BeApproximately(0.6, 1e-6);

        // DetectionList containing a NaN confidence must fail closed instead of silently degrading to missing
        var nanList = new ClearVision.Product.Core.ValueObjects.DetectionList(new[]
        {
            new ClearVision.Product.Core.ValueObjects.DetectionResult("defect", float.NaN, 10, 10, 20, 20)
        });
        DualModalVotingCore.TryExecute(parameters, new DualModalVotingNormalizedInputs(nanList, true), out _, out var nanErr)
            .Should().BeFalse();
        nanErr.Should().Contain("non-finite");
    }
}
