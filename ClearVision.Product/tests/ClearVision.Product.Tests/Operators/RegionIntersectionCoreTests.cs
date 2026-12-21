using System.Diagnostics;
using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "Stage12Regression")]
public class RegionIntersectionCoreTests
{
    [Fact]
    public void TryValidateParameters_WithNullOperator_ShouldFailClosed()
    {
        RegionIntersectionCore.TryValidateParameters(null!, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryValidateParameters_WithNoParameters_ShouldSucceed()
    {
        var op = new Operator("RegionIntersection", OperatorType.RegionIntersection, 0, 0);
        RegionIntersectionCore.TryValidateParameters(op, out var error).Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void TryValidateParameters_WithUnknownParameter_ShouldFailClosed()
    {
        var op = new Operator("RegionIntersection", OperatorType.RegionIntersection, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Threshold", 128, "int"));

        RegionIntersectionCore.TryValidateParameters(op, out var error).Should().BeFalse();
        error.Should().Contain("Unknown parameter");
        error.Should().Contain("Threshold");
    }

    [Fact]
    public void TryValidateParameters_WithDuplicateParameter_ShouldFailClosed()
    {
        var op = new Operator("RegionIntersection", OperatorType.RegionIntersection, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Foo", 1, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("foo", 2, "int"));

        RegionIntersectionCore.TryValidateParameters(op, out var error).Should().BeFalse();
        error.Should().Contain("Duplicate parameter");
    }

    [Fact]
    public void TryValidateParameters_WithEmptyParameterName_ShouldFailClosed()
    {
        var op = new Operator("RegionIntersection", OperatorType.RegionIntersection, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter(" ", 1, "int"));

        RegionIntersectionCore.TryValidateParameters(op, out var error).Should().BeFalse();
        error.Should().Contain("empty");
    }

    [Fact]
    public void TryResolveInputs_WithNullOrEmptyDictionary_ShouldFailClosed()
    {
        RegionIntersectionCore.TryResolveInputs(null, out _, out _, out var nullError).Should().BeFalse();
        nullError.Should().Contain("Region1");

        RegionIntersectionCore.TryResolveInputs(new Dictionary<string, object>(), out _, out _, out var emptyError).Should().BeFalse();
        emptyError.Should().Contain("Region1");
    }

    [Fact]
    public void TryResolveInputs_WithMissingRegion2_ShouldFailClosed()
    {
        var inputs = new Dictionary<string, object> { ["Region1"] = new Region() };

        RegionIntersectionCore.TryResolveInputs(inputs, out _, out _, out var error).Should().BeFalse();
        error.Should().Contain("Region2");
    }

    [Fact]
    public void TryResolveInputs_WithFrameworkInjectedContextEntries_ShouldSucceed()
    {
        var r1 = new Region([new RunLength(2, 2, 5)]);
        var r2 = new Region([new RunLength(2, 3, 6)]);
        var inputs = new Dictionary<string, object>
        {
            ["region1"] = r1,
            ["REGION2"] = r2,
            ["__spatial_context"] = "ctx"
        };

        RegionIntersectionCore.TryResolveInputs(inputs, out var out1, out var out2, out var error).Should().BeTrue(error);
        out1.Should().BeSameAs(r1);
        out2.Should().BeSameAs(r2);
        inputs.Should().ContainKeys("Region1", "Region2", "__spatial_context");
    }

    [Fact]
    public void TryResolveInputs_WithCaseConflictingDuplicateKeys_ShouldFailClosed()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Region1"] = new Region(),
            ["region1"] = new Region(),
            ["Region2"] = new Region()
        };

        RegionIntersectionCore.TryResolveInputs(inputs, out _, out _, out var error).Should().BeFalse();
        error.Should().Contain("Ambiguous");
    }

    [Fact]
    public void TryResolveInputs_WithLowercasePorts_ShouldNormalizeKeysInPlace()
    {
        var r1 = CreateRect(0, 0, 5, 5);
        var r2 = CreateRect(2, 2, 5, 5);
        var inputs = new Dictionary<string, object>
        {
            ["region1"] = r1,
            ["rEgIoN2"] = r2
        };

        RegionIntersectionCore.TryResolveInputs(inputs, out var out1, out var out2, out var error).Should().BeTrue(error);
        out1.Should().BeSameAs(r1);
        out2.Should().BeSameAs(r2);
        inputs.Should().ContainKeys("Region1", "Region2");
        inputs.Should().NotContainKeys("region1", "rEgIoN2");
    }

    [Fact]
    public void TryResolveInputs_WithNonRegionTypes_ShouldFailClosed()
    {
        var inputs1 = new Dictionary<string, object>
        {
            ["Region1"] = "not-a-region",
            ["Region2"] = new Region()
        };
        RegionIntersectionCore.TryResolveInputs(inputs1, out _, out _, out var err1).Should().BeFalse();
        err1.Should().Contain("Region1").And.Contain("String");

        var inputs2 = new Dictionary<string, object>
        {
            ["Region1"] = new Region(),
            ["Region2"] = 12345
        };
        RegionIntersectionCore.TryResolveInputs(inputs2, out _, out _, out var err2).Should().BeFalse();
        err2.Should().Contain("Region2").And.Contain("Int32");
    }

    [Fact]
    public void TryResolveInputs_WithNullRegionValue_ShouldFailClosed()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Region1"] = null!,
            ["Region2"] = new Region()
        };

        RegionIntersectionCore.TryResolveInputs(inputs, out _, out _, out var error).Should().BeFalse();
        error.Should().Contain("Region1");
    }

    [Fact]
    public void TryIntersect_WithNullRegions_ShouldFailClosed()
    {
        RegionIntersectionCore.TryIntersect(null!, new Region(), out _, out var err1).Should().BeFalse();
        err1.Should().Contain("Region1");

        RegionIntersectionCore.TryIntersect(new Region(), null!, out _, out var err2).Should().BeFalse();
        err2.Should().Contain("Region2");
    }

    [Fact]
    public void TryIntersect_WithEmptyRegion_ShouldReturnEmptyZeroElement()
    {
        var a = CreateRect(10, 10, 5, 5);
        var empty = new Region();

        RegionIntersectionCore.TryIntersect(a, empty, out var r1, out var e1).Should().BeTrue(e1);
        r1.Region.IsEmpty.Should().BeTrue();
        r1.Area.Should().Be(0);
        r1.Region1Area.Should().Be(25);
        r1.Region2Area.Should().Be(0);
        r1.OverlapRatio.Should().Be(0.0);

        RegionIntersectionCore.TryIntersect(empty, a, out var r2, out var e2).Should().BeTrue(e2);
        r2.Region.IsEmpty.Should().BeTrue();
        r2.Area.Should().Be(0);
        r2.Region1Area.Should().Be(0);
        r2.Region2Area.Should().Be(25);
        r2.OverlapRatio.Should().Be(0.0);
    }

    [Fact]
    public void TryIntersect_WithDisjointRegions_ShouldReturnEmpty()
    {
        var a = CreateRect(0, 0, 10, 10);
        var b = CreateRect(10, 0, 10, 10); // adjacent, not overlapping

        RegionIntersectionCore.TryIntersect(a, b, out var res, out var error).Should().BeTrue(error);
        res.Region.IsEmpty.Should().BeTrue();
        res.Area.Should().Be(0);
        res.Region1Area.Should().Be(100);
        res.Region2Area.Should().Be(100);
        res.OverlapRatio.Should().Be(0.0);
    }

    [Fact]
    public void TryIntersect_WithInterleavedMultiRunSameRow_ShouldComputeExactOverlap()
    {
        var r1 = new Region([
            new RunLength(5, 0, 10),
            new RunLength(5, 15, 25),
            new RunLength(5, 30, 40)
        ]);
        var r2 = new Region([
            new RunLength(5, 3, 7),
            new RunLength(5, 9, 17),
            new RunLength(5, 22, 35),
            new RunLength(5, 40, 45)
        ]);

        RegionIntersectionCore.TryIntersect(r1, r2, out var res, out var error).Should().BeTrue(error);
        // Expected overlaps on Y=5: [3,7](5), [9,10](2), [15,17](3), [22,25](4), [30,35](6), [40,40](1) => total 21
        res.Region.RunLengths.Should().Equal(
            new RunLength(5, 3, 7),
            new RunLength(5, 9, 10),
            new RunLength(5, 15, 17),
            new RunLength(5, 22, 25),
            new RunLength(5, 30, 35),
            new RunLength(5, 40, 40));
        res.Area.Should().Be(21);
        res.Region1Area.Should().Be(11 + 11 + 11);
        res.Region2Area.Should().Be(5 + 9 + 14 + 6);
        res.OverlapRatio.Should().BeApproximately(21.0 / 33.0, 1e-12);
    }

    [Fact]
    public void TryIntersect_WithUnmergedOverlappingUnsortedRuns_ShouldDeduplicateAndCapOverlapRatio()
    {
        var r1 = new Region
        {
            RunLengths =
            [
                new RunLength(10, 5, 15),
                new RunLength(10, 0, 10),
                new RunLength(10, 16, 20), // adjacent to [5,15] -> merges to [0,20]
                new RunLength(10, 8, 12),  // duplicate subset
                new RunLength(10, 30, 25)  // degenerate EndX < StartX -> ignored
            ]
        };
        var r2 = new Region
        {
            RunLengths =
            [
                new RunLength(10, 10, 20),
                new RunLength(10, 5, 15),
                new RunLength(10, 12, 18),
                new RunLength(10, 5, 5)
            ]
        };

        RegionIntersectionCore.TryIntersect(r1, r2, out var res, out var error).Should().BeTrue(error);
        res.Region1Area.Should().Be(21); // [0,20]
        res.Region2Area.Should().Be(16); // [5,20]
        res.Area.Should().Be(16);
        res.OverlapRatio.Should().Be(1.0);
        res.OverlapRatio.Should().BeLessThanOrEqualTo(1.0);
        res.Region.RunLengths.Should().Equal(new RunLength(10, 5, 20));
    }

    [Fact]
    public void TryIntersect_ShouldSatisfyBooleanAlgebraLaws()
    {
        var a = new Region([
            new RunLength(0, 0, 10),
            new RunLength(1, 0, 10),
            new RunLength(2, 5, 15)
        ]);
        var b = new Region([
            new RunLength(1, 3, 12),
            new RunLength(2, 0, 8),
            new RunLength(3, 0, 10)
        ]);
        var c = new Region([
            new RunLength(1, 5, 20),
            new RunLength(2, 4, 12)
        ]);

        // Idempotence: A ∩ A == A
        RegionIntersectionCore.TryIntersect(a, a, out var aa, out _).Should().BeTrue();
        aa.Region.RunLengths.Should().Equal(a.RunLengths);
        aa.OverlapRatio.Should().Be(1.0);

        // Commutativity: A ∩ B == B ∩ A
        RegionIntersectionCore.TryIntersect(a, b, out var ab, out _).Should().BeTrue();
        RegionIntersectionCore.TryIntersect(b, a, out var ba, out _).Should().BeTrue();
        ab.Region.RunLengths.Should().Equal(ba.Region.RunLengths);
        ab.Area.Should().Be(ba.Area);

        // Associativity: (A ∩ B) ∩ C == A ∩ (B ∩ C)
        RegionIntersectionCore.TryIntersect(b, c, out var bc, out _).Should().BeTrue();
        RegionIntersectionCore.TryIntersect(ab.Region, c, out var ab_c, out _).Should().BeTrue();
        RegionIntersectionCore.TryIntersect(a, bc.Region, out var a_bc, out _).Should().BeTrue();
        ab_c.Region.RunLengths.Should().Equal(a_bc.Region.RunLengths);
        ab_c.Area.Should().Be(a_bc.Area);

        // Subset absorption: (A ∩ B) ∩ A == A ∩ B
        RegionIntersectionCore.TryIntersect(ab.Region, a, out var ab_a, out _).Should().BeTrue();
        ab_a.Region.RunLengths.Should().Equal(ab.Region.RunLengths);
    }

    [Fact]
    public void TryIntersect_WithIntMinAndMaxBounds_ShouldNotOverflow()
    {
        var r1 = new Region([
            new RunLength(int.MinValue, int.MinValue, int.MinValue + 2),
            new RunLength(int.MaxValue, int.MaxValue - 2, int.MaxValue)
        ]);
        var r2 = new Region([
            new RunLength(int.MinValue, int.MinValue + 1, int.MinValue + 5),
            new RunLength(int.MaxValue, int.MaxValue - 1, int.MaxValue)
        ]);

        RegionIntersectionCore.TryIntersect(r1, r2, out var res, out var error).Should().BeTrue(error);
        res.Region.RunLengths.Should().Equal(
            new RunLength(int.MinValue, int.MinValue + 1, int.MinValue + 2),
            new RunLength(int.MaxValue, int.MaxValue - 1, int.MaxValue));
        res.Area.Should().Be(4);
        res.Region1Area.Should().Be(6);
        res.Region2Area.Should().Be(7);
    }

    [Fact]
    public void TryIntersect_WhenNormalizedAreaExceedsIntMax_ShouldFailClosed()
    {
        var huge = new Region([new RunLength(0, int.MinValue, int.MaxValue)]);
        var other = new Region([new RunLength(0, 0, 5)]);

        RegionIntersectionCore.TryIntersect(huge, other, out _, out var error).Should().BeFalse();
        error.Should().Contain("Int32.MaxValue");
    }

    [Fact]
    public void TryIntersect_WithLargeFragmentedRegions_ShouldCompleteLinearly()
    {
        const int runCount = 20_000;
        var runs1 = new List<RunLength>(runCount);
        var runs2 = new List<RunLength>(runCount);
        for (int i = 0; i < runCount; i++)
        {
            int x = i * 4;
            runs1.Add(new RunLength(i / 200, x, x + 2));
            runs2.Add(new RunLength(i / 200, x + 1, x + 3));
        }

        var r1 = new Region(runs1);
        var r2 = new Region(runs2);

        var sw = Stopwatch.StartNew();
        RegionIntersectionCore.TryIntersect(r1, r2, out var res, out var error).Should().BeTrue(error);
        sw.Stop();

        res.Area.Should().Be(runCount * 2);
        res.Region.RunLengths.Count.Should().Be(runCount);
        sw.ElapsedMilliseconds.Should().BeLessThan(2000);
    }

    [Fact]
    public void CreatePreviewCanvasPlan_WithEmptyRegions_ShouldReturnMinimumCanvas()
    {
        var plan = RegionIntersectionCore.CreatePreviewCanvasPlan(new Region(), new Region(), new Region());
        plan.Width.Should().Be(RegionIntersectionCore.MinPreviewCanvasWidth);
        plan.Height.Should().Be(RegionIntersectionCore.MinPreviewCanvasHeight);
        plan.OffsetX.Should().Be(0);
        plan.OffsetY.Should().Be(0);
        plan.IsClipped.Should().BeFalse();
    }

    [Fact]
    public void CreatePreviewCanvasPlan_WithExtremeIntBounds_ShouldClampWithoutOverflow()
    {
        var r1 = new Region([new RunLength(int.MinValue, int.MinValue, int.MinValue + 1)]);
        var r2 = new Region([new RunLength(int.MaxValue, int.MaxValue - 1, int.MaxValue)]);

        var plan = RegionIntersectionCore.CreatePreviewCanvasPlan(r1, r2);
        plan.Width.Should().Be(RegionIntersectionCore.MaxPreviewCanvasWidth);
        plan.Height.Should().Be(RegionIntersectionCore.MaxPreviewCanvasHeight);
        plan.IsClipped.Should().BeTrue();
        plan.OffsetX.Should().Be((long)RegionIntersectionCore.PreviewPaddingPx - int.MinValue);
        plan.OffsetY.Should().Be((long)RegionIntersectionCore.PreviewPaddingPx - int.MinValue);
    }

    [Fact]
    public void TryClipRunToViewport_WithExtremeCoordinates_ShouldClipSafely()
    {
        var run = new RunLength(int.MinValue, int.MinValue, int.MinValue + 50);
        long offset = (long)RegionIntersectionCore.PreviewPaddingPx - int.MinValue;

        var ok = RegionIntersectionCore.TryClipRunToViewport(
            run,
            offset,
            offset,
            400,
            300,
            out var destY,
            out var startX,
            out var endX);

        ok.Should().BeTrue();
        destY.Should().Be(RegionIntersectionCore.PreviewPaddingPx);
        startX.Should().Be(RegionIntersectionCore.PreviewPaddingPx);
        endX.Should().Be(RegionIntersectionCore.PreviewPaddingPx + 50);
    }

    [Fact]
    public void TryClipRunToViewport_OutOfBoundsOrDegenerate_ShouldReturnFalse()
    {
        RegionIntersectionCore.TryClipRunToViewport(new RunLength(10, 5, 3), 0, 0, 100, 100, out _, out _, out _).Should().BeFalse();
        RegionIntersectionCore.TryClipRunToViewport(new RunLength(100, 0, 10), 0, 0, 100, 100, out _, out _, out _).Should().BeFalse();
        RegionIntersectionCore.TryClipRunToViewport(new RunLength(5, 100, 120), 0, 0, 100, 100, out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void RegionIntersectionOperator_ShouldNotDeclareImageContractProvider()
    {
        var attrs = typeof(RegionIntersectionOperator).GetCustomAttributes<OperatorImageContractProviderAttribute>(inherit: true);
        attrs.Should().BeEmpty();
    }

    [Fact]
    public void RegionIntersectionOperator_ShouldDeclareExpectedDependenciesAndVersion()
    {
        var meta = typeof(RegionIntersectionOperator).GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var deps = typeof(RegionIntersectionOperator).GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToList();
        deps.Should().NotBeEmpty();
    }

    private static Region CreateRect(int x, int y, int width, int height)
    {
        var runs = new List<RunLength>(height);
        for (int row = y; row < y + height; row++)
        {
            runs.Add(new RunLength(row, x, x + width - 1));
        }
        return new Region(runs);
    }
}
