// LocalDeformableMatchingCoreTests.cs
// Pure managed unit tests for LocalDeformableMatchingCore and LocalDeformableMatchingExactImageContractProvider.
// Runs on Linux without OpenCvSharp native dependencies.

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

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class LocalDeformableMatchingCoreTests
{
    private static readonly string[] AllDepths = ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];
    private static readonly int[] AllChannels = [1, 2, 3, 4];

    private static Operator CreateOperator() =>
        new("LocalDeformableMatching_Core", OperatorType.LocalDeformableMatching, 0, 0);

    private static void SetParam(Operator op, string name, object value, string dataType = "object")
    {
        var existing = op.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.SetValue(value);
            return;
        }

        op.Parameters.Add(TestHelpers.CreateParameter(name, value, dataType));
    }

    [Fact]
    public void TryResolveParameters_WithDefaults_ShouldSucceedWithExpectedDefaults()
    {
        var op = CreateOperator();

        var ok = LocalDeformableMatchingCore.TryResolveParameters(op, out var p, out var error);

        ok.Should().BeTrue(error);
        error.Should().BeEmpty();
        p.TemplatePath.Should().BeEmpty();
        p.PyramidLevels.Should().Be(3);
        p.TpsGridSize.Should().Be(4);
        p.TpsLambda.Should().Be(0.01);
        p.MaxDeformation.Should().Be(20.0);
        p.OcclusionThreshold.Should().Be(0.3);
        p.MinMatchScore.Should().Be(0.6);
        p.EnableFallback.Should().BeFalse();
        p.MaxIterations.Should().Be(5);
        p.ConvergenceThreshold.Should().Be(0.5);
        p.MaxMatches.Should().Be(5);
        p.CandidateThreshold.Should().Be(0.65);
        p.EnableNms.Should().BeTrue();
        p.NmsThreshold.Should().Be(0.35);
        p.ParallelCandidates.Should().BeTrue();
    }

    [Theory]
    [InlineData("PyramidLevels", 0)]
    [InlineData("PyramidLevels", 7)]
    [InlineData("TPSGridSize", 1)]
    [InlineData("TPSGridSize", 9)]
    [InlineData("MaxIterations", 0)]
    [InlineData("MaxIterations", 21)]
    [InlineData("MaxMatches", 0)]
    [InlineData("MaxMatches", 21)]
    public void TryResolveParameters_WithOutOfRangeInt_ShouldFail(string name, int value)
    {
        var op = CreateOperator();
        SetParam(op, name, value, "int");

        LocalDeformableMatchingCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain(name);
    }

    [Theory]
    [InlineData("TPSLambda", 0.0001)]
    [InlineData("TPSLambda", 1.5)]
    [InlineData("MaxDeformation", 4.9)]
    [InlineData("MaxDeformation", 100.1)]
    [InlineData("OcclusionThreshold", 0.05)]
    [InlineData("OcclusionThreshold", 0.95)]
    [InlineData("MinMatchScore", -0.01)]
    [InlineData("MinMatchScore", 1.01)]
    [InlineData("ConvergenceThreshold", 0.05)]
    [InlineData("ConvergenceThreshold", 5.5)]
    [InlineData("CandidateThreshold", 0.05)]
    [InlineData("CandidateThreshold", 1.05)]
    [InlineData("NmsThreshold", -0.01)]
    [InlineData("NmsThreshold", 1.01)]
    public void TryResolveParameters_WithOutOfRangeDouble_ShouldFail(string name, double value)
    {
        var op = CreateOperator();
        SetParam(op, name, value, "double");

        LocalDeformableMatchingCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain(name);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void TryResolveParameters_WithNonFiniteDoubleString_ShouldFail(string value)
    {
        var op = CreateOperator();
        SetParam(op, "TPSLambda", value, "double");

        LocalDeformableMatchingCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("TPSLambda");
    }

    [Fact]
    public void TryReadStrictDoubleValue_WithRawNonFiniteDouble_ShouldReturnFalse()
    {
        LocalDeformableMatchingCore.TryReadStrictDoubleValue(double.NaN, 0.5, out _).Should().BeFalse();
        LocalDeformableMatchingCore.TryReadStrictDoubleValue(double.PositiveInfinity, 0.5, out _).Should().BeFalse();
        LocalDeformableMatchingCore.TryReadStrictDoubleValue(double.NegativeInfinity, 0.5, out _).Should().BeFalse();
        LocalDeformableMatchingCore.TryReadStrictDoubleValue(float.NaN, 0.5, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_WithThousandsSeparatorString_ShouldFail()
    {
        var op = CreateOperator();
        SetParam(op, "MaxDeformation", "1,000.0", "string");

        LocalDeformableMatchingCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_WithBoolForNumericParam_ShouldFail()
    {
        var op = CreateOperator();
        SetParam(op, "PyramidLevels", true, "bool");
        LocalDeformableMatchingCore.TryResolveParameters(op, out _, out _).Should().BeFalse();

        var op2 = CreateOperator();
        SetParam(op2, "MinMatchScore", false, "bool");
        LocalDeformableMatchingCore.TryResolveParameters(op2, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_WithJsonElements_ShouldParseCorrectly()
    {
        using var doc = JsonDocument.Parse("""
        {
          "PyramidLevels": 4,
          "TPSGridSize": 6,
          "TPSLambda": 0.05,
          "MaxDeformation": 30.5,
          "OcclusionThreshold": 0.4,
          "MinMatchScore": 0.7,
          "EnableFallback": true,
          "MaxIterations": 8,
          "ConvergenceThreshold": 1.2,
          "MaxMatches": 10,
          "CandidateThreshold": 0.55,
          "EnableNms": true,
          "NmsThreshold": 0.45,
          "ParallelCandidates": false,
          "TemplatePath": "templates/sample.png"
        }
        """);

        var op = CreateOperator();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            SetParam(op, prop.Name, prop.Value.Clone(), "json");
        }

        LocalDeformableMatchingCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.PyramidLevels.Should().Be(4);
        p.TpsGridSize.Should().Be(6);
        p.TpsLambda.Should().BeApproximately(0.05, 1e-9);
        p.MaxDeformation.Should().BeApproximately(30.5, 1e-9);
        p.OcclusionThreshold.Should().BeApproximately(0.4, 1e-9);
        p.MinMatchScore.Should().BeApproximately(0.7, 1e-9);
        p.EnableFallback.Should().BeTrue();
        p.MaxIterations.Should().Be(8);
        p.ConvergenceThreshold.Should().BeApproximately(1.2, 1e-9);
        p.MaxMatches.Should().Be(10);
        p.CandidateThreshold.Should().BeApproximately(0.55, 1e-9);
        p.EnableNms.Should().BeTrue();
        p.NmsThreshold.Should().BeApproximately(0.45, 1e-9);
        p.ParallelCandidates.Should().BeFalse();
        p.TemplatePath.Should().Be("templates/sample.png");
    }

    [Fact]
    public void TryResolveParameters_WhenEnableNmsIsFalse_ShouldPhysicallyIsolateDirtyNmsThreshold()
    {
        var op = CreateOperator();
        SetParam(op, "EnableNms", false, "bool");
        SetParam(op, "NmsThreshold", "NaN", "double");

        LocalDeformableMatchingCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.EnableNms.Should().BeFalse();
        p.NmsThreshold.Should().Be(LocalDeformableMatchingCore.DefaultNmsThreshold);

        SetParam(op, "NmsThreshold", "invalid-dirty-value", "string");
        LocalDeformableMatchingCore.TryResolveParameters(op, out p, out error).Should().BeTrue(error);
        p.NmsThreshold.Should().Be(LocalDeformableMatchingCore.DefaultNmsThreshold);

        SetParam(op, "NmsThreshold", 99.0, "double");
        LocalDeformableMatchingCore.TryResolveParameters(op, out p, out error).Should().BeTrue(error);
        p.NmsThreshold.Should().Be(LocalDeformableMatchingCore.DefaultNmsThreshold);
    }

    [Fact]
    public void TryResolveParameters_WithEmptyTemplatePath_ShouldRemainValid()
    {
        var op = CreateOperator();
        SetParam(op, "TemplatePath", "   ", "string");

        LocalDeformableMatchingCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.TemplatePath.Should().BeEmpty();
    }

    [Fact]
    public void Metadata_ShouldDeclareTemplateSatisfiedByPort_SingleCnfNmsRule_AndDependencies()
    {
        var type = typeof(LocalDeformableMatchingOperator);

        var contractAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(LocalDeformableMatchingExactImageContractProvider));

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>().ToList();
        var templateRule = rules.Single(r => r.Parameter == "TemplatePath");
        templateRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        templateRule.ResourceKind.Should().Be(OperatorResourceKind.TemplateResource);
        templateRule.SatisfiedByInputPorts.Should().BeEquivalentTo(["Template"]);

        var nmsRule = rules.Single(r => r.Parameter == "NmsThreshold");
        nmsRule.DisabledWhenAll.Should().Equal(["EnableNms!=true"]);
        nmsRule.HiddenWhenAll.Should().Equal(["EnableNms!=true"]);
        nmsRule.IgnoredWhenAll.Should().Equal(["EnableNms!=true"]);

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(d => d.DependencyType)
            .ToList();
        deps.Should().Contain(typeof(LocalDeformableMatchingCore));
        deps.Should().Contain(typeof(LocalDeformableMatchingExactImageContractProvider));
        deps.Should().Contain(typeof(LocalDeformableMovingLeastSquaresHelper));
        deps.Should().Contain(typeof(ImageContractVariantFactory));
        deps.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        deps.Should().Contain(typeof(OperatorImageDepthHelper));
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseAndRejectUnknownOrDuplicate()
    {
        var inputs = new Dictionary<string, object>
        {
            ["image"] = "img",
            ["TEMPLATE"] = "tmpl"
        };

        LocalDeformableMatchingCore.TryNormalizeInputPorts(inputs, out var normalized, out var error).Should().BeTrue(error);
        normalized!.Keys.Should().BeEquivalentTo(["Image", "Template"]);
        inputs.Keys.Should().BeEquivalentTo(["Image", "Template"]);

        var flowInjected = new Dictionary<string, object>
        {
            ["image"] = "img",
            ["MinMatchScore"] = 0.65,
            ["TPSGridSize"] = 4,
            ["__spatial_context"] = "ctx"
        };
        LocalDeformableMatchingCore.TryNormalizeInputPorts(flowInjected, out _, out error).Should().BeTrue(error);
        flowInjected.Should().ContainKeys("Image", "MinMatchScore", "TPSGridSize", "__spatial_context");
        flowInjected.Should().NotContainKey("image");

        var dup = new Dictionary<string, object> { ["Image"] = "a", ["image"] = "b" };
        LocalDeformableMatchingCore.TryNormalizeInputPorts(dup, out _, out error).Should().BeFalse();
        error.Should().Contain("Duplicate");
    }

    [Fact]
    public void ClampRegularizationLambda_ShouldProtectAgainstNonPositiveAndNonFinite()
    {
        LocalDeformableMatchingCore.ClampRegularizationLambda(0.0).Should().Be(LocalDeformableMatchingCore.SafeLambdaFloor);
        LocalDeformableMatchingCore.ClampRegularizationLambda(-1.0).Should().Be(LocalDeformableMatchingCore.SafeLambdaFloor);
        LocalDeformableMatchingCore.ClampRegularizationLambda(double.NaN).Should().Be(LocalDeformableMatchingCore.SafeLambdaFloor);
        LocalDeformableMatchingCore.ClampRegularizationLambda(double.PositiveInfinity).Should().Be(LocalDeformableMatchingCore.SafeLambdaFloor);
        LocalDeformableMatchingCore.ClampRegularizationLambda(0.025).Should().Be(0.025);
    }

    [Fact]
    public void ValidateControlGrid_ShouldRejectInvalidGridOrZeroSpan()
    {
        LocalDeformableMatchingCore.ValidateControlGrid(1, 100, 100, out _).Should().BeFalse();
        LocalDeformableMatchingCore.ValidateControlGrid(9, 100, 100, out _).Should().BeFalse();
        LocalDeformableMatchingCore.ValidateControlGrid(4, 0, 100, out _).Should().BeFalse();
        LocalDeformableMatchingCore.ValidateControlGrid(4, 100, double.NaN, out _).Should().BeFalse();
        LocalDeformableMatchingCore.ValidateControlGrid(4, 120, 80, out var reason).Should().BeTrue(reason);
    }

    [Fact]
    public void AreControlPointsDegenerate_ShouldDetectCollinearZeroSpanAndNonFinite()
    {
        var collinear = new[]
        {
            new LocalDeformableMatchingPoint2D(0, 0),
            new LocalDeformableMatchingPoint2D(10, 10),
            new LocalDeformableMatchingPoint2D(20, 20)
        };
        LocalDeformableMatchingCore.AreControlPointsDegenerate(collinear).Should().BeTrue();

        var nonFinite = new[]
        {
            new LocalDeformableMatchingPoint2D(0, 0),
            new LocalDeformableMatchingPoint2D(10, 0),
            new LocalDeformableMatchingPoint2D(double.NaN, 10)
        };
        LocalDeformableMatchingCore.AreControlPointsDegenerate(nonFinite).Should().BeTrue();

        var triangle = new[]
        {
            new LocalDeformableMatchingPoint2D(0, 0),
            new LocalDeformableMatchingPoint2D(10, 0),
            new LocalDeformableMatchingPoint2D(0, 10)
        };
        LocalDeformableMatchingCore.AreControlPointsDegenerate(triangle).Should().BeFalse();
    }

    [Fact]
    public void ClampDeformationDisplacement_ShouldCapMagnitudeAndRejectNonFinite()
    {
        var refPt = new LocalDeformableMatchingPoint2D(10, 20);
        var farPt = new LocalDeformableMatchingPoint2D(40, 60); // distance = 50
        var clamped = LocalDeformableMatchingCore.ClampDeformationDisplacement(refPt, farPt, 10.0);

        LocalDeformableMatchingCore.ComputeDisplacementMagnitude(refPt, clamped).Should().BeApproximately(10.0, 1e-6);
        LocalDeformableMatchingCore.ClampDeformationDisplacement(refPt, new LocalDeformableMatchingPoint2D(double.NaN, 20), 10.0)
            .Should().Be(refPt);
    }

    [Fact]
    public void ComputeMeanDeformationMagnitude_ShouldIgnoreNonFiniteAndEmpty()
    {
        LocalDeformableMatchingCore.ComputeMeanDeformationMagnitude([], []).Should().Be(0.0);

        var ctrl = new[]
        {
            new LocalDeformableMatchingPoint2D(0, 0),
            new LocalDeformableMatchingPoint2D(10, 0),
            new LocalDeformableMatchingPoint2D(20, 0)
        };
        var def = new[]
        {
            new LocalDeformableMatchingPoint2D(3, 4), // 5
            new LocalDeformableMatchingPoint2D(10, 1), // 1
            new LocalDeformableMatchingPoint2D(double.NaN, 0) // ignored
        };
        LocalDeformableMatchingCore.ComputeMeanDeformationMagnitude(ctrl, def).Should().BeApproximately(3.0, 1e-9);
    }

    [Fact]
    public void ComputeOcclusionRate_ShouldGuardZeroSupportAndClamp()
    {
        LocalDeformableMatchingCore.ComputeOcclusionRate(5, 0).Should().Be(1.0);
        LocalDeformableMatchingCore.ComputeOcclusionRate(0, 100).Should().Be(0.0);
        LocalDeformableMatchingCore.ComputeOcclusionRate(25, 100).Should().BeApproximately(0.25, 1e-9);
        LocalDeformableMatchingCore.ComputeOcclusionRate(150, 100).Should().Be(1.0);
        LocalDeformableMatchingCore.ComputeOcclusionRate(-5, 100).Should().Be(0.0);
    }

    [Fact]
    public void ComputeScoreWithOcclusionPenalty_ShouldPenalizeAboveThresholdAndGuardNonFinite()
    {
        var okScore = LocalDeformableMatchingCore.ComputeScoreWithOcclusionPenalty(0.9, 0.8, 10.0, 0.2, 0.3);
        var penalizedScore = LocalDeformableMatchingCore.ComputeScoreWithOcclusionPenalty(0.9, 0.8, 10.0, 0.6, 0.3);
        penalizedScore.Should().BeLessThan(okScore);

        LocalDeformableMatchingCore.ComputeScoreWithOcclusionPenalty(double.NaN, 0.8, 10.0, 0.2, 0.3).Should().Be(0.0);
    }

    [Fact]
    public void SelectAcceptedCandidatesDeterministic_ShouldBeInvariantToParallelArrivalOrderAndRespectNms()
    {
        var items = new[]
        {
            new MockCandidate(0, true, true, 0.85, 0.90, new LocalDeformableMatchingRect(100, 100, 40, 40)),
            new MockCandidate(1, true, true, 0.85, 0.90, new LocalDeformableMatchingRect(10, 100, 40, 40)),
            new MockCandidate(2, true, true, 0.85, 0.90, new LocalDeformableMatchingRect(10, 10, 40, 40)),
            new MockCandidate(3, true, true, 0.84, 0.80, new LocalDeformableMatchingRect(12, 12, 40, 40)), // overlaps #2
            new MockCandidate(4, true, true, 0.50, 0.60, new LocalDeformableMatchingRect(200, 200, 40, 40)) // below threshold
        };

        var orderA = LocalDeformableMatchingCore.SelectAcceptedCandidatesDeterministic(
            items, c => c.ToKey(), c => c.Box, 0.6, enableNms: true, nmsThreshold: 0.35, maxMatches: 5);
        var orderB = LocalDeformableMatchingCore.SelectAcceptedCandidatesDeterministic(
            items.Reverse(), c => c.ToKey(), c => c.Box, 0.6, enableNms: true, nmsThreshold: 0.35, maxMatches: 5);

        orderA.Select(c => c.Index).Should().Equal([2, 1, 0]);
        orderB.Select(c => c.Index).Should().Equal(orderA.Select(c => c.Index));

        var withoutNms = LocalDeformableMatchingCore.SelectAcceptedCandidatesDeterministic(
            items, c => c.ToKey(), c => c.Box, 0.6, enableNms: false, nmsThreshold: 0.0, maxMatches: 5);
        withoutNms.Select(c => c.Index).Should().Equal([2, 1, 0, 3]);
    }

    [Fact]
    public void SubdivideLineSegment_ShouldSplitSegmentsExceedingMaxSpan()
    {
        var shortSegs = LocalDeformableMatchingCore.SubdivideLineSegment(
            new LocalDeformableMatchingPoint2D(0, 0),
            new LocalDeformableMatchingPoint2D(100, 100),
            8192.0);
        shortSegs.Should().HaveCount(1);

        var longSegs = LocalDeformableMatchingCore.SubdivideLineSegment(
            new LocalDeformableMatchingPoint2D(0, 0),
            new LocalDeformableMatchingPoint2D(20000, 0),
            8192.0);
        longSegs.Count.Should().Be(3);
        longSegs[0].Start.Should().Be(new LocalDeformableMatchingPoint2D(0, 0));
        longSegs[^1].End.Should().Be(new LocalDeformableMatchingPoint2D(20000, 0));
    }

    [Fact]
    public void ExactImageContractProvider_ShouldDeclare56ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new LocalDeformableMatchingExactImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.LocalDeformableMatching, ["Image", "Template"], OperatorLifecycle.Experimental);

        contracts.Should().HaveCount(2);
        foreach (var contract in contracts)
        {
            contract.Variants.Should().HaveCount(28);
            contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
            contract.InputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
            contract.OutputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
            contract.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");
            contract.Variants.Should().NotContain(v =>
                v.Admission == ImageContractAdmission.Unknown ||
                v.Verification == ImageContractVerification.Unknown);

            foreach (var depth in AllDepths)
            {
                foreach (var channels in AllChannels)
                {
                    var variant = contract.Variants.Single(v => v.Depth == depth && v.Channels == channels);
                    variant.Condition.Should().NotContainEquivalentOf("MinMax");
                    variant.ConversionPolicy.Should().NotContainEquivalentOf("MinMax");
                    variant.OutputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
                    variant.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");

                    var shouldAllow = depth is "CV_8U" or "CV_16U" or "CV_32F" && channels is 1 or 3 or 4;
                    if (shouldAllow)
                    {
                        variant.Admission.Should().Be(ImageContractAdmission.Allowed);
                        if (depth == "CV_32F")
                        {
                            variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                            variant.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
                        }
                    }
                    else
                    {
                        variant.Admission.Should().Be(ImageContractAdmission.Rejected);
                        variant.Verification.Should().Be(ImageContractVerification.VerifiedRejection);
                    }
                }
            }
        }
    }

    private sealed record MockCandidate(
        int Index,
        bool IsSuccess,
        bool VerificationPassed,
        double Score,
        double CandidateScore,
        LocalDeformableMatchingRect Box)
    {
        public LocalDeformableMatchingCandidateRankingKey ToKey() =>
            new(IsSuccess, VerificationPassed, Score, CandidateScore, Box.X, Box.Y, Index);
    }
}
