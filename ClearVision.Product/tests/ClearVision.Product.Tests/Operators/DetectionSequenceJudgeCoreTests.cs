using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class DetectionSequenceJudgeCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareCoreDependencyAndSingleCnfRulesPerParameter()
    {
        var type = typeof(DetectionSequenceJudgeOperator);

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false).ToList();
        deps.Should().Contain(d => d.DependencyType == typeof(DetectionSequenceJudgeCore));

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToList();
        rules.Should().NotBeEmpty();

        var duplicateRuleParams = rules
            .GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        duplicateRuleParams.Should().BeEmpty("each target parameter may have at most one CNF OperatorParameterRule");

        rules.Single(r => r.Parameter == "ExpectedSlots").SatisfiedByInputPorts.Should().BeEquivalentTo("SlotPoints");
        rules.Single(r => r.Parameter == "PerspectiveSrcPointsJson").SatisfiedByInputPorts.Should().BeEquivalentTo("PerspectiveSrcPoints");
        rules.Single(r => r.Parameter == "PerspectiveDstPointsJson").SatisfiedByInputPorts.Should().BeEquivalentTo("PerspectiveDstPoints");

        // No Image input/output ports should exist on this operator.
        var inputImagePorts = type.GetCustomAttributes<InputPortAttribute>(inherit: false)
            .Where(p => p.DataType == PortDataType.Image);
        var outputImagePorts = type.GetCustomAttributes<OutputPortAttribute>(inherit: false)
            .Where(p => p.DataType == PortDataType.Image);
        inputImagePorts.Should().BeEmpty();
        outputImagePorts.Should().BeEmpty();

        // Nested PerspectiveContext contract must exist without any Mat field.
        var perspectiveContextType = type.GetNestedType("PerspectiveContext", BindingFlags.NonPublic | BindingFlags.Public);
        perspectiveContextType.Should().NotBeNull();
        perspectiveContextType!.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Should().NotContain(f => f.FieldType.Name == "Mat");
    }

    [Fact]
    public void TryValidateAndParseParameters_WithDuplicateParameter_ShouldFail()
    {
        var op = CreateOperator(groupingMode: "SingleRow");
        op.AddParameter(TestHelpers.CreateParameter("minconfidence", 0.5, "double"));

        var ok = DetectionSequenceJudgeCore.TryValidateAndParseParameters(op, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Duplicate parameter");
    }

    [Theory]
    [InlineData("MinConfidence", "1,0", "double")]
    [InlineData("MinConfidence", "NaN", "string")]
    [InlineData("MinConfidence", "Infinity", "string")]
    [InlineData("MinConfidence", "-0.1", "double")]
    [InlineData("MinConfidence", "1.1", "double")]
    [InlineData("MinConfidence", true, "bool")]
    [InlineData("ExpectedCount", 2.5, "double")]
    [InlineData("ExpectedCount", "3.0", "string")]
    [InlineData("ExpectedCount", "1,000", "string")]
    [InlineData("ExpectedCount", true, "bool")]
    [InlineData("ExpectedCount", -1, "int")]
    [InlineData("ExpectedCount", 257, "int")]
    [InlineData("AllowMissing", "yes", "string")]
    [InlineData("AllowDuplicate", 1, "int")]
    public void TryValidateAndParseParameters_WithStrictInvalidValues_ShouldFail(string name, object value, string dataType)
    {
        var op = CreateOperator(groupingMode: "SingleRow");
        SetOrReplaceParameter(op, name, value, dataType);

        var ok = DetectionSequenceJudgeCore.TryValidateAndParseParameters(op, out _, out var error);

        ok.Should().BeFalse($"parameter {name}={value} must be rejected");
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryValidateAndParseParameters_ShouldIsolateInactiveGroupingModeParameters()
    {
        // SingleRow ignores RowTolerance, SlotTolerance, ExpectedSlots.
        var singleRow = CreateOperator(groupingMode: "SingleRow", expectedSlots: "not-valid-slots");
        SetOrReplaceParameter(singleRow, "RowTolerance", -99.0, "double");
        SetOrReplaceParameter(singleRow, "SlotTolerance", "NaN", "string");
        DetectionSequenceJudgeCore.TryValidateAndParseParameters(singleRow, out var srOpts, out var srErr)
            .Should().BeTrue(srErr);
        srOpts!.ExpectedSlots.Should().BeEmpty();
        srOpts.RowTolerance.Should().Be(0.0);
        srOpts.SlotTolerance.Should().Be(0.0);

        // RowCluster validates RowTolerance, but ignores SlotTolerance and ExpectedSlots.
        var rowCluster = CreateOperator(groupingMode: "RowCluster", expectedSlots: "invalid");
        SetOrReplaceParameter(rowCluster, "RowTolerance", 12.5, "double");
        SetOrReplaceParameter(rowCluster, "SlotTolerance", -1.0, "double");
        DetectionSequenceJudgeCore.TryValidateAndParseParameters(rowCluster, out var rcOpts, out var rcErr)
            .Should().BeTrue(rcErr);
        rcOpts!.RowTolerance.Should().Be(12.5);
        rcOpts.ExpectedSlots.Should().BeEmpty();

        // Auto mode validates RowTolerance, SlotTolerance, and ExpectedSlots.
        var autoBadSlot = CreateOperator(groupingMode: "Auto", expectedSlots: "bad-json");
        DetectionSequenceJudgeCore.TryValidateAndParseParameters(autoBadSlot, out _, out _)
            .Should().BeFalse();

        // Empty SatisfiedByInputPorts parameters pass static validation in SlotAssignment.
        var slotEmpty = CreateOperator(groupingMode: "SlotAssignment", expectedSlots: "");
        DetectionSequenceJudgeCore.TryValidateAndParseParameters(slotEmpty, out _, out var slotErr)
            .Should().BeTrue(slotErr);
    }

    [Fact]
    public void TryComputeHomography_WithLargeCoordinates_ShouldStayAccurateViaHartleyNormalization()
    {
        const double offset = 10_000.0;
        var src = new[]
        {
            new DetectionSequenceJudgePoint2D(offset + 0, offset + 0),
            new DetectionSequenceJudgePoint2D(offset + 200, offset + 0),
            new DetectionSequenceJudgePoint2D(offset + 180, offset + 150),
            new DetectionSequenceJudgePoint2D(offset + 20, offset + 150)
        };
        var dst = new[]
        {
            new DetectionSequenceJudgePoint2D(0, 0),
            new DetectionSequenceJudgePoint2D(100, 0),
            new DetectionSequenceJudgePoint2D(100, 100),
            new DetectionSequenceJudgePoint2D(0, 100)
        };

        DetectionSequenceJudgeCore.TryComputeHomography(src, dst, out var h, out var error)
            .Should().BeTrue(error);
        h.IsValid.Should().BeTrue();

        for (var i = 0; i < 4; i++)
        {
            DetectionSequenceJudgeCore.TryTransformPoint(src[i], h, out var mapped, out var tErr)
                .Should().BeTrue(tErr);
            mapped.X.Should().BeApproximately(dst[i].X, 1e-6);
            mapped.Y.Should().BeApproximately(dst[i].Y, 1e-6);
        }

        // Midpoint of top edge maps to (50, 0).
        var topMid = new DetectionSequenceJudgePoint2D(offset + 100, offset + 0);
        DetectionSequenceJudgeCore.TryTransformPoint(topMid, h, out var mappedTopMid, out var midErr)
            .Should().BeTrue(midErr);
        mappedTopMid.X.Should().BeApproximately(50.0, 1e-6);
        mappedTopMid.Y.Should().BeApproximately(0.0, 1e-6);
    }

    [Theory]
    [InlineData("[[0,0],[100,0],[100,100]]")] // only 3 points
    [InlineData("[[0,0],[100,0],[100,100],[0,100],[50,50]]")] // 5 points
    [InlineData("[[0,0],[50,0],[100,0],[0,100]]")] // collinear triple
    [InlineData("[[0,0],[0,0],[100,100],[0,100]]")] // coincident points
    [InlineData("[[0,0],[100,0],[100,100],[0,100]]")] // valid dst checked against bowtie below
    public void TryComputeHomography_WithDegenerateOrInvalidSourceQuad_ShouldReject(string srcJson)
    {
        if (srcJson == "[[0,0],[100,0],[100,100],[0,100]]")
        {
            // Self-intersecting bowtie quad as dst
            var srcValid = new[]
            {
                new DetectionSequenceJudgePoint2D(0, 0),
                new DetectionSequenceJudgePoint2D(100, 0),
                new DetectionSequenceJudgePoint2D(100, 100),
                new DetectionSequenceJudgePoint2D(0, 100)
            };
            var bowtieDst = new[]
            {
                new DetectionSequenceJudgePoint2D(0, 0),
                new DetectionSequenceJudgePoint2D(100, 100),
                new DetectionSequenceJudgePoint2D(100, 0),
                new DetectionSequenceJudgePoint2D(0, 100)
            };
            DetectionSequenceJudgeCore.TryComputeHomography(srcValid, bowtieDst, out _, out var bowtieErr)
                .Should().BeFalse();
            bowtieErr.Should().NotBeNullOrWhiteSpace();
            return;
        }

        DetectionSequenceJudgeCore.TryParsePointString(srcJson, out var src).Should().BeTrue();
        var dst = new[]
        {
            new DetectionSequenceJudgePoint2D(0, 0),
            new DetectionSequenceJudgePoint2D(100, 0),
            new DetectionSequenceJudgePoint2D(100, 100),
            new DetectionSequenceJudgePoint2D(0, 100)
        };

        DetectionSequenceJudgeCore.TryComputeHomography(src, dst, out _, out var err)
            .Should().BeFalse();
        err.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryComputeHomography_WithConcaveQuadOrReversedWinding_ShouldReject()
    {
        var square = new[]
        {
            new DetectionSequenceJudgePoint2D(0, 0),
            new DetectionSequenceJudgePoint2D(100, 0),
            new DetectionSequenceJudgePoint2D(100, 100),
            new DetectionSequenceJudgePoint2D(0, 100)
        };
        var concave = new[]
        {
            new DetectionSequenceJudgePoint2D(0, 0),
            new DetectionSequenceJudgePoint2D(100, 0),
            new DetectionSequenceJudgePoint2D(40, 40),
            new DetectionSequenceJudgePoint2D(0, 100)
        };
        var reversedSquare = new[]
        {
            new DetectionSequenceJudgePoint2D(0, 0),
            new DetectionSequenceJudgePoint2D(0, 100),
            new DetectionSequenceJudgePoint2D(100, 100),
            new DetectionSequenceJudgePoint2D(100, 0)
        };
        var nonFinite = new[]
        {
            new DetectionSequenceJudgePoint2D(0, 0),
            new DetectionSequenceJudgePoint2D(double.NaN, 0),
            new DetectionSequenceJudgePoint2D(100, 100),
            new DetectionSequenceJudgePoint2D(0, 100)
        };

        DetectionSequenceJudgeCore.TryComputeHomography(concave, square, out _, out _).Should().BeFalse();
        DetectionSequenceJudgeCore.TryComputeHomography(square, reversedSquare, out _, out var orientErr).Should().BeFalse();
        orientErr.Should().Contain("orientation");
        DetectionSequenceJudgeCore.TryComputeHomography(nonFinite, square, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryTransformPoint_NearVanishingLine_ShouldFailClosed()
    {
        // Trapezoid narrows toward y -> -infinity; construct vanishing point test.
        var src = new[]
        {
            new DetectionSequenceJudgePoint2D(0, 0),
            new DetectionSequenceJudgePoint2D(100, 0),
            new DetectionSequenceJudgePoint2D(60, 100),
            new DetectionSequenceJudgePoint2D(40, 100)
        };
        var dst = new[]
        {
            new DetectionSequenceJudgePoint2D(0, 0),
            new DetectionSequenceJudgePoint2D(100, 0),
            new DetectionSequenceJudgePoint2D(100, 100),
            new DetectionSequenceJudgePoint2D(0, 100)
        };

        DetectionSequenceJudgeCore.TryComputeHomography(src, dst, out var h, out var err)
            .Should().BeTrue(err);

        // Sides x = 0.4y and x = 100 - 0.4y meet at y = 125 (vanishing line).
        DetectionSequenceJudgeCore.TryTransformPoint(
            new DetectionSequenceJudgePoint2D(50, 125),
            h,
            out _,
            out var vanishErr).Should().BeFalse();
        vanishErr.Should().Contain("vanishing line");
    }

    [Theory]
    [InlineData("10:20;30:40", true)]
    [InlineData("[[10,20],[30.5,40.25]]", true)]
    [InlineData("[{\"x\":10,\"y\":20},{\"X\":30,\"Y\":40}]", true)]
    [InlineData("1,000:20", false)]
    [InlineData("NaN:20", false)]
    [InlineData("Infinity:20", false)]
    [InlineData("10:20;30", false)]
    [InlineData("[{\"x\":10}]", false)]
    [InlineData("[]", false)]
    public void TryParsePointString_ShouldEnforceStrictInvariantCultureFormat(string raw, bool expectedOk)
    {
        DetectionSequenceJudgeCore.TryParsePointString(raw, out var pts).Should().Be(expectedOk);
        if (expectedOk)
        {
            pts.Should().HaveCount(2);
        }
    }

    [Fact]
    public void Evaluate_WithInvalidDetectionGeometry_ShouldFailClosed()
    {
        var opts = new DetectionSequenceJudgeOptions(
            ExpectedLabels: new[] { "A" },
            SortBy: "CenterX",
            Direction: "Ascending",
            GroupingMode: "SingleRow",
            ExpectedCount: 1,
            MinConfidence: 0.0,
            AllowMissing: false,
            AllowDuplicate: false,
            RowTolerance: 0.0,
            SlotTolerance: 0.0,
            ExpectedSlots: string.Empty,
            PerspectiveSrcPointsJson: string.Empty,
            PerspectiveDstPointsJson: string.Empty);

        DetectionSequenceJudgeCore.Evaluate(
            opts,
            new[] { new DetectionResult("A", 0.9f, float.NaN, 0f, 10f, 10f) },
            Array.Empty<DetectionSequenceJudgePoint2D>(),
            DetectionSequenceJudgeHomography.Empty).IsSuccess.Should().BeFalse();

        DetectionSequenceJudgeCore.Evaluate(
            opts,
            new[] { new DetectionResult("A", 0.9f, 0f, 0f, -5f, 10f) },
            Array.Empty<DetectionSequenceJudgePoint2D>(),
            DetectionSequenceJudgeHomography.Empty).IsSuccess.Should().BeFalse();

        DetectionSequenceJudgeCore.Evaluate(
            opts,
            new[] { new DetectionResult("A", float.PositiveInfinity, 0f, 0f, 10f, 10f) },
            Array.Empty<DetectionSequenceJudgePoint2D>(),
            DetectionSequenceJudgeHomography.Empty).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_WithIdenticalSortKeys_ShouldBreakTiesDeterministicallyAcrossPermutations()
    {
        var opts = new DetectionSequenceJudgeOptions(
            ExpectedLabels: new[] { "A", "B", "C" },
            SortBy: "CenterX",
            Direction: "Ascending",
            GroupingMode: "SingleRow",
            ExpectedCount: 3,
            MinConfidence: 0.0,
            AllowMissing: false,
            AllowDuplicate: false,
            RowTolerance: 0.0,
            SlotTolerance: 0.0,
            ExpectedSlots: string.Empty,
            PerspectiveSrcPointsJson: string.Empty,
            PerspectiveDstPointsJson: string.Empty);

        var a = new DetectionResult("A", 0.9f, 10f, 10f, 10f, 10f);
        var b = new DetectionResult("B", 0.9f, 10f, 10f, 10f, 10f);
        var c = new DetectionResult("C", 0.9f, 10f, 10f, 10f, 10f);

        var r1 = DetectionSequenceJudgeCore.Evaluate(opts, new[] { c, a, b }, Array.Empty<DetectionSequenceJudgePoint2D>(), DetectionSequenceJudgeHomography.Empty);
        var r2 = DetectionSequenceJudgeCore.Evaluate(opts, new[] { b, c, a }, Array.Empty<DetectionSequenceJudgePoint2D>(), DetectionSequenceJudgeHomography.Empty);

        r1.IsSuccess.Should().BeTrue();
        r2.IsSuccess.Should().BeTrue();
        r1.ActualOrder.Should().Equal("A", "B", "C");
        r2.ActualOrder.Should().Equal("A", "B", "C");
    }

    [Fact]
    public void Evaluate_AutoMode_ShouldResolveSlotAssignmentRowClusterOrSingleRow()
    {
        var baseOpts = new DetectionSequenceJudgeOptions(
            ExpectedLabels: new[] { "A", "B" },
            SortBy: "CenterX",
            Direction: "Ascending",
            GroupingMode: "Auto",
            ExpectedCount: 2,
            MinConfidence: 0.0,
            AllowMissing: false,
            AllowDuplicate: false,
            RowTolerance: 0.0,
            SlotTolerance: 0.0,
            ExpectedSlots: string.Empty,
            PerspectiveSrcPointsJson: string.Empty,
            PerspectiveDstPointsJson: string.Empty);

        var dets = new[]
        {
            new DetectionResult("A", 0.9f, 10f, 10f, 8f, 8f),
            new DetectionResult("B", 0.9f, 30f, 10f, 8f, 8f)
        };

        var singleRes = DetectionSequenceJudgeCore.Evaluate(baseOpts, dets, Array.Empty<DetectionSequenceJudgePoint2D>(), DetectionSequenceJudgeHomography.Empty);
        singleRes.Diagnostics["GroupingModeResolved"].Should().Be("SingleRow");

        var rowRes = DetectionSequenceJudgeCore.Evaluate(baseOpts with { RowTolerance = 10.0 }, dets, Array.Empty<DetectionSequenceJudgePoint2D>(), DetectionSequenceJudgeHomography.Empty);
        rowRes.Diagnostics["GroupingModeResolved"].Should().Be("RowCluster");

        var slotRes = DetectionSequenceJudgeCore.Evaluate(baseOpts, dets, new[]
        {
            new DetectionSequenceJudgePoint2D(14, 14),
            new DetectionSequenceJudgePoint2D(34, 14)
        }, DetectionSequenceJudgeHomography.Empty);
        slotRes.Diagnostics["GroupingModeResolved"].Should().Be("SlotAssignment");
    }

    [Fact]
    public async Task SlotAssignment_ShouldIsolateSortBy_And_MixedPortParameterPerspective_ShouldHonorSatisfiedByInputPorts()
    {
        var sut = new DetectionSequenceJudgeOperator(Microsoft.Extensions.Logging.Abstractions.NullLogger<DetectionSequenceJudgeOperator>.Instance);

        // 1. SlotAssignment physically isolates dirty SortBy during both ValidateParameters and ExecuteAsync.
        var slotOp = CreateOperator(groupingMode: "SlotAssignment", expectedSlots: "10:10;40:10");
        SetOrReplaceParameter(slotOp, "SortBy", "INVALID_SORT_FIELD", "string");
        SetOrReplaceParameter(slotOp, "ExpectedLabels", "A,B", "string");
        sut.ValidateParameters(slotOp).IsValid.Should().BeTrue();

        var slotExec = await sut.ExecuteAsync(slotOp, new Dictionary<string, object>
        {
            ["Detections"] = new DetectionList(new[]
            {
                new DetectionResult("B", 0.9f, 36, 6, 8, 8),
                new DetectionResult("A", 0.9f, 6, 6, 8, 8)
            })
        });
        slotExec.IsSuccess.Should().BeTrue(slotExec.ErrorMessage);
        slotExec.OutputData!["IsMatch"].Should().Be(true);

        // 2. Single-side PerspectiveDstPointsJson passes static ValidateParameters (SatisfiedByInputPorts),
        //    succeeds when PerspectiveSrcPoints port is connected, and fails closed at runtime if port is omitted.
        var perspOp = CreateOperator(groupingMode: "SingleRow");
        SetOrReplaceParameter(perspOp, "ExpectedLabels", "L,R", "string");
        SetOrReplaceParameter(perspOp, "PerspectiveSrcPointsJson", "", "string");
        SetOrReplaceParameter(perspOp, "PerspectiveDstPointsJson", "[[0,0],[100,0],[100,100],[0,100]]", "string");

        sut.ValidateParameters(perspOp).IsValid.Should().BeTrue("PerspectiveSrcPointsJson can be satisfied by PerspectiveSrcPoints input port");

        var missingPortExec = await sut.ExecuteAsync(perspOp, new Dictionary<string, object>
        {
            ["Detections"] = new DetectionList(new[]
            {
                new DetectionResult("L", 0.95f, 10, 10, 10, 10),
                new DetectionResult("R", 0.95f, 60, 10, 10, 10)
            })
        });
        missingPortExec.IsSuccess.Should().BeFalse("unpaired perspective configuration without port must fail closed at runtime");

        var mixedPortExec = await sut.ExecuteAsync(perspOp, new Dictionary<string, object>
        {
            ["Detections"] = new DetectionList(new[]
            {
                new DetectionResult("L", 0.95f, 10, 10, 10, 10),
                new DetectionResult("R", 0.95f, 60, 10, 10, 10)
            }),
            ["PerspectiveSrcPoints"] = new List<Position>
            {
                new(0, 0),
                new(100, 0),
                new(100, 100),
                new(0, 100)
            }
        });
        mixedPortExec.IsSuccess.Should().BeTrue(mixedPortExec.ErrorMessage);
        mixedPortExec.OutputData!["PerspectiveApplied"].Should().Be(true);
        mixedPortExec.OutputData["IsMatch"].Should().Be(true);
    }

    private static Operator CreateOperator(string groupingMode = "SingleRow", string expectedSlots = "")
    {
        var op = new Operator("judge", OperatorType.DetectionSequenceJudge, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ExpectedLabels", "", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SortBy", "CenterX", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Direction", "Ascending", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectedCount", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MinConfidence", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("AllowMissing", false, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("AllowDuplicate", false, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("GroupingMode", groupingMode, "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExpectedSlots", expectedSlots, "string"));
        op.AddParameter(TestHelpers.CreateParameter("RowTolerance", 0.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("SlotTolerance", 0.0, "double"));
        return op;
    }

    private static void SetOrReplaceParameter(Operator op, string name, object value, string dataType)
    {
        var existing = op.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            op.Parameters.Remove(existing);
        }

        op.AddParameter(TestHelpers.CreateParameter(name, value, dataType));
    }

    [Fact]
    public void Evaluate_AllowDuplicateOrderAndSlotAssignmentBinding_ShouldHandleRepeatedPatternsAndRejectMisplacedSlots()
    {
        // 1. AllowDuplicate=true: A -> B -> A must succeed when expected is A -> B -> A, while out-of-order A -> B -> A -> C for expected A -> B -> C must fail
        var repeatOpts = new DetectionSequenceJudgeOptions(
            ExpectedLabels: new[] { "A", "B", "A" },
            SortBy: "CenterX",
            Direction: "Ascending",
            GroupingMode: "SingleRow",
            ExpectedCount: 0,
            MinConfidence: 0.0,
            AllowMissing: false,
            AllowDuplicate: true,
            RowTolerance: 0.0,
            SlotTolerance: 0.0,
            ExpectedSlots: string.Empty,
            PerspectiveSrcPointsJson: string.Empty,
            PerspectiveDstPointsJson: string.Empty);

        var validAba = new[]
        {
            new DetectionResult("A", 0.9f, 10, 10, 10, 10),
            new DetectionResult("B", 0.9f, 40, 10, 10, 10),
            new DetectionResult("A", 0.9f, 70, 10, 10, 10)
        };
        DetectionSequenceJudgeCore.Evaluate(repeatOpts, validAba, Array.Empty<DetectionSequenceJudgePoint2D>(), DetectionSequenceJudgeHomography.Empty).IsMatch.Should().BeTrue();

        var abcOpts = repeatOpts with { ExpectedLabels = new[] { "A", "B", "C" } };
        var outOfOrderAbac = new[]
        {
            new DetectionResult("A", 0.9f, 10, 10, 10, 10),
            new DetectionResult("B", 0.9f, 30, 10, 10, 10),
            new DetectionResult("A", 0.9f, 50, 10, 10, 10),
            new DetectionResult("C", 0.9f, 70, 10, 10, 10)
        };
        DetectionSequenceJudgeCore.Evaluate(abcOpts, outOfOrderAbac, Array.Empty<DetectionSequenceJudgePoint2D>(), DetectionSequenceJudgeHomography.Empty).IsMatch.Should().BeFalse();

        // 2. SlotAssignment + AllowMissing=true: placing B in slot 0 (expected A) while slot 1 (expected B) is empty must fail
        var slotOpts = repeatOpts with
        {
            ExpectedLabels = new[] { "A", "B" },
            GroupingMode = "SlotAssignment",
            AllowMissing = true,
            AllowDuplicate = false,
            SlotTolerance = 15.0
        };
        var slots = new[]
        {
            new DetectionSequenceJudgePoint2D(20, 20),
            new DetectionSequenceJudgePoint2D(100, 20)
        };
        var misplacedInSlot0 = new[]
        {
            new DetectionResult("B", 0.95f, 15, 15, 10, 10)
        };
        var slotRes = DetectionSequenceJudgeCore.Evaluate(slotOpts, misplacedInSlot0, slots, DetectionSequenceJudgeHomography.Empty);
        slotRes.IsMatch.Should().BeFalse();
        slotRes.Message.Should().Contain("Slot label mismatch");

        // 3. Extra slot beyond ExpectedLabels occupied by an unexpected label must be rejected
        var threeSlots = new[]
        {
            new DetectionSequenceJudgePoint2D(20, 20),
            new DetectionSequenceJudgePoint2D(100, 20),
            new DetectionSequenceJudgePoint2D(180, 20)
        };
        var extraSlotDetections = new[]
        {
            new DetectionResult("A", 0.95f, 15, 15, 10, 10),
            new DetectionResult("X", 0.95f, 175, 15, 10, 10)
        };
        var extraSlotRes = DetectionSequenceJudgeCore.Evaluate(slotOpts, extraSlotDetections, threeSlots, DetectionSequenceJudgeHomography.Empty);
        extraSlotRes.IsMatch.Should().BeFalse();
        extraSlotRes.Message.Should().Contain("unexpected label");
    }
}
