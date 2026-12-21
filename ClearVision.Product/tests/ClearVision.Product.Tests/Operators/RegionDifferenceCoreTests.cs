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
public class RegionDifferenceCoreTests
{
    [Fact]
    public void TryValidateParameters_WithValidEmptyOperator_ShouldSucceed()
    {
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);

        var ok = RegionDifferenceCore.TryValidateParameters(op, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void TryValidateParameters_WithNullOperator_ShouldFailClosed()
    {
        var ok = RegionDifferenceCore.TryValidateParameters(null!, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryValidateParameters_WithUnknownParameter_ShouldFailClosed()
    {
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("UnexpectedParam", 123, "int"));

        var ok = RegionDifferenceCore.TryValidateParameters(op, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Unknown parameter");
    }

    [Fact]
    public void TryValidateParameters_WithDuplicateParameter_ShouldFailClosed()
    {
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Threshold", 1, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("threshold", 2, "int"));

        var ok = RegionDifferenceCore.TryValidateParameters(op, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Duplicate parameter");
    }

    [Fact]
    public void TryResolveInputs_WithDifferentCasing_ShouldNormalizeKeys()
    {
        var r1 = CreateRectangle(0, 0, 5, 5);
        var r2 = CreateRectangle(2, 2, 3, 3);
        var inputs = new Dictionary<string, object>
        {
            ["region1"] = r1,
            ["REGION2"] = r2
        };

        var ok = RegionDifferenceCore.TryResolveInputs(inputs, out var resolved1, out var resolved2, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        resolved1.Should().BeSameAs(r1);
        resolved2.Should().BeSameAs(r2);
        inputs.Should().ContainKeys("Region1", "Region2");
        inputs.Should().NotContainKeys("region1", "REGION2");
    }

    [Theory]
    [InlineData("Region1", "region1")]
    [InlineData("Region2", "REGION2")]
    public void TryResolveInputs_WithAmbiguousDuplicateKeys_ShouldFailClosed(string keyA, string keyB)
    {
        var inputs = new Dictionary<string, object>
        {
            [keyA] = new Region(),
            [keyB] = new Region()
        };
        if (!keyA.Equals("Region1", StringComparison.OrdinalIgnoreCase))
        {
            inputs["Region1"] = new Region();
        }
        else
        {
            inputs["Region2"] = new Region();
        }

        var ok = RegionDifferenceCore.TryResolveInputs(inputs, out _, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Ambiguous");
    }

    [Fact]
    public void TryResolveInputs_WithFrameworkInjectedContextEntries_ShouldSucceed()
    {
        var r1 = new Region([new RunLength(1, 0, 5)]);
        var r2 = new Region([new RunLength(1, 2, 3)]);
        var inputs = new Dictionary<string, object>
        {
            ["region1"] = r1,
            ["REGION2"] = r2,
            ["__spatial_context"] = "ctx"
        };

        var ok = RegionDifferenceCore.TryResolveInputs(inputs, out var out1, out var out2, out var error);

        ok.Should().BeTrue(error);
        out1.Should().BeSameAs(r1);
        out2.Should().BeSameAs(r2);
        inputs.Should().ContainKeys("Region1", "Region2", "__spatial_context");
    }

    [Fact]
    public void TryResolveInputs_WithNullOrMissingPorts_ShouldFailClosed()
    {
        RegionDifferenceCore.TryResolveInputs(null, out _, out _, out var errNull).Should().BeFalse();
        errNull.Should().Contain("Region1");

        RegionDifferenceCore.TryResolveInputs(new Dictionary<string, object>(), out _, out _, out var errEmpty).Should().BeFalse();
        errEmpty.Should().Contain("Region1");

        RegionDifferenceCore.TryResolveInputs(new Dictionary<string, object> { ["Region1"] = new Region() }, out _, out _, out var errMissing2).Should().BeFalse();
        errMissing2.Should().Contain("Region2");

        RegionDifferenceCore.TryResolveInputs(new Dictionary<string, object> { ["Region2"] = new Region() }, out _, out _, out var errMissing1).Should().BeFalse();
        errMissing1.Should().Contain("Region1");
    }

    [Fact]
    public void TryResolveInputs_WithNonRegionTypes_ShouldFailClosed()
    {
        var inputs1 = new Dictionary<string, object>
        {
            ["Region1"] = "not-a-region",
            ["Region2"] = new Region()
        };
        RegionDifferenceCore.TryResolveInputs(inputs1, out _, out _, out var err1).Should().BeFalse();
        err1.Should().Contain("Region1").And.Contain("Region");

        var inputs2 = new Dictionary<string, object>
        {
            ["Region1"] = new Region(),
            ["Region2"] = 42
        };
        RegionDifferenceCore.TryResolveInputs(inputs2, out _, out _, out var err2).Should().BeFalse();
        err2.Should().Contain("Region2").And.Contain("Region");
    }

    [Fact]
    public void TryComputeDifference_SingleBRunSpanningMultipleARuns_ShouldCutAllCorrectly()
    {
        var a = new Region([
            new RunLength(10, 0, 10),
            new RunLength(10, 15, 25),
            new RunLength(10, 30, 40)
        ]);
        var b = new Region([
            new RunLength(10, 5, 35)
        ]);

        var ok = RegionDifferenceCore.TryComputeDifference(a, b, out var result, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        result.Region.RunLengths.Should().Equal(
            new RunLength(10, 0, 4),
            new RunLength(10, 36, 40));
        result.Area.Should().Be(10);
        result.Region1Area.Should().Be(33);
        result.Region2Area.Should().Be(31);
        result.RemovedArea.Should().Be(23);
    }

    [Fact]
    public void TryComputeDifference_MultipleBRunsPunchingHolesInSingleARun_ShouldPreserveAllSegments()
    {
        var a = new Region([new RunLength(5, 0, 100)]);
        var b = new Region([
            new RunLength(5, 10, 19),
            new RunLength(5, 30, 39),
            new RunLength(5, 60, 79),
            new RunLength(5, 95, 110)
        ]);

        var ok = RegionDifferenceCore.TryComputeDifference(a, b, out var result, out _);

        ok.Should().BeTrue();
        result.Region.RunLengths.Should().Equal(
            new RunLength(5, 0, 9),
            new RunLength(5, 20, 29),
            new RunLength(5, 40, 59),
            new RunLength(5, 80, 94));
        result.Area.Should().Be(10 + 10 + 20 + 15);
        result.RemovedArea.Should().Be(101 - result.Area);
    }

    [Fact]
    public void TryComputeDifference_WithBStartAtIntMinValue_ShouldNotUnderflow()
    {
        var a = new Region([new RunLength(0, int.MinValue, int.MinValue + 10)]);
        var b = new Region([new RunLength(0, int.MinValue, int.MinValue + 3)]);

        var ok = RegionDifferenceCore.TryComputeDifference(a, b, out var result, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        result.Region.RunLengths.Should().Equal(new RunLength(0, int.MinValue + 4, int.MinValue + 10));
        result.Area.Should().Be(7);
        result.RemovedArea.Should().Be(4);
    }

    [Fact]
    public void TryComputeDifference_WithBEndAtIntMaxValue_ShouldNotOverflowOrLoop()
    {
        var a = new Region([new RunLength(0, int.MaxValue - 10, int.MaxValue)]);
        var b = new Region([new RunLength(0, int.MaxValue - 3, int.MaxValue)]);

        var ok = RegionDifferenceCore.TryComputeDifference(a, b, out var result, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        result.Region.RunLengths.Should().Equal(new RunLength(0, int.MaxValue - 10, int.MaxValue - 4));
        result.Area.Should().Be(7);
        result.RemovedArea.Should().Be(4);
    }

    [Fact]
    public void TryComputeDifference_WithSinglePixelBAtIntMinAndMax_ShouldHandleSafely()
    {
        var a = new Region([
            new RunLength(0, int.MinValue, int.MinValue + 2),
            new RunLength(1, int.MaxValue - 2, int.MaxValue)
        ]);
        var b = new Region([
            new RunLength(0, int.MinValue, int.MinValue),
            new RunLength(1, int.MaxValue, int.MaxValue)
        ]);

        var ok = RegionDifferenceCore.TryComputeDifference(a, b, out var result, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        result.Region.RunLengths.Should().Equal(
            new RunLength(0, int.MinValue + 1, int.MinValue + 2),
            new RunLength(1, int.MaxValue - 2, int.MaxValue - 1));
        result.Area.Should().Be(4);
        result.RemovedArea.Should().Be(2);
    }

    [Fact]
    public void TryComputeDifference_WithUnsortedOverlappingAdjacentAndDegenerateRuns_ShouldNormalize()
    {
        var a = new Region([
            new RunLength(2, 10, 5), // degenerate, ignored
            new RunLength(2, 5, 10),
            new RunLength(2, 0, 4),  // adjacent to [5,10]
            new RunLength(2, 8, 12), // overlaps [5,10]
            new RunLength(1, 3, 6)
        ]);
        var b = new Region([
            new RunLength(2, 20, 10), // degenerate, ignored
            new RunLength(2, 4, 7),
            new RunLength(2, 6, 8)    // overlaps [4,7]
        ]);

        var ok = RegionDifferenceCore.TryComputeDifference(a, b, out var result, out _);

        ok.Should().BeTrue();
        result.Region1Area.Should().Be(4 + 13);
        result.Region2Area.Should().Be(5);
        result.RemovedArea.Should().Be(5);
        result.Area.Should().Be(12);
        result.Region.RunLengths.Should().Equal(
            new RunLength(1, 3, 6),
            new RunLength(2, 0, 3),
            new RunLength(2, 9, 12));
    }

    [Fact]
    public void TryComputeDifference_WithAreaExceedingIntMaxValue_ShouldFailClosed()
    {
        var hugeA = new Region([
            new RunLength(0, 0, int.MaxValue - 1),
            new RunLength(1, 0, 10)
        ]);
        var empty = new Region();

        var ok = RegionDifferenceCore.TryComputeDifference(hugeA, empty, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Int32.MaxValue");
    }

    [Fact]
    public void TryComputeDifference_SelfDifference_ShouldReturnEmpty()
    {
        var a = CreateRectangle(10, 20, 15, 10);

        var ok = RegionDifferenceCore.TryComputeDifference(a, a, out var result, out _);

        ok.Should().BeTrue();
        result.Region.IsEmpty.Should().BeTrue();
        result.Area.Should().Be(0);
        result.Region1Area.Should().Be(a.Area);
        result.Region2Area.Should().Be(a.Area);
        result.RemovedArea.Should().Be(a.Area);
    }

    [Fact]
    public void TryComputeDifference_EmptyIdentities_ShouldHold()
    {
        var a = CreateRectangle(5, 5, 10, 8);
        var empty = new Region();

        var ok1 = RegionDifferenceCore.TryComputeDifference(a, empty, out var res1, out _);
        ok1.Should().BeTrue();
        res1.Area.Should().Be(a.Area);
        res1.RemovedArea.Should().Be(0);
        res1.Region2Area.Should().Be(0);

        var ok2 = RegionDifferenceCore.TryComputeDifference(empty, a, out var res2, out _);
        ok2.Should().BeTrue();
        res2.Region.IsEmpty.Should().BeTrue();
        res2.Area.Should().Be(0);
        res2.Region1Area.Should().Be(0);
        res2.Region2Area.Should().Be(a.Area);
        res2.RemovedArea.Should().Be(0);
    }

    [Fact]
    public void TryComputeDifference_ShouldSatisfyDisjointnessAndAreaConservation()
    {
        var aRuns = new List<RunLength>();
        var bRuns = new List<RunLength>();
        for (int y = 0; y < 30; y++)
        {
            aRuns.Add(new RunLength(y, 0, 40));
            if (y % 2 == 0)
            {
                bRuns.Add(new RunLength(y, 5, 15));
                bRuns.Add(new RunLength(y, 25, 45));
            }
        }

        var a = new Region(aRuns);
        var b = new Region(bRuns);

        var ok = RegionDifferenceCore.TryComputeDifference(a, b, out var result, out _);
        ok.Should().BeTrue();

        // Verify disjointness: (A \ B) ∩ B == ∅
        for (int y = 0; y < 30; y++)
        {
            for (int x = 0; x <= 45; x++)
            {
                bool inDiff = result.Region.ContainsPoint(x, y);
                bool inB = b.ContainsPoint(x, y);
                bool inA = a.ContainsPoint(x, y);
                (inDiff && inB).Should().BeFalse($"pixel ({x}, {y}) cannot be in both A\\B and B");
                inDiff.Should().Be(inA && !inB, $"pixel ({x}, {y}) must satisfy A\\B membership");
            }
        }

        // Verify area conservation: |A \ B| + RemovedArea == |A|
        (result.Area + result.RemovedArea).Should().Be(result.Region1Area);
    }

    [Fact]
    public void TryComputeDifference_With20000RunsEach_ShouldCompleteQuicklyAndAccurately()
    {
        const int runCount = 20_000;
        var aRuns = new List<RunLength>(runCount);
        var bRuns = new List<RunLength>(runCount);

        for (int i = 0; i < runCount; i++)
        {
            int y = i / 10;
            int offset = (i % 10) * 20;
            aRuns.Add(new RunLength(y, offset, offset + 15)); // length 16
            bRuns.Add(new RunLength(y, offset + 5, offset + 10)); // removes 6
        }

        var a = new Region(aRuns);
        var b = new Region(bRuns);

        var sw = Stopwatch.StartNew();
        var ok = RegionDifferenceCore.TryComputeDifference(a, b, out var result, out var error);
        sw.Stop();

        ok.Should().BeTrue(error);
        result.Region1Area.Should().Be(runCount * 16);
        result.Region2Area.Should().Be(runCount * 6);
        result.Area.Should().Be(runCount * 10);
        result.RemovedArea.Should().Be(runCount * 6);
        sw.ElapsedMilliseconds.Should().BeLessThan(2000);
    }

    [Fact]
    public void TryComputeDifference_WithNullRegion_ShouldFailClosed()
    {
        RegionDifferenceCore.TryComputeDifference(null!, new Region(), out _, out var err1).Should().BeFalse();
        err1.Should().Contain("Region1");

        RegionDifferenceCore.TryComputeDifference(new Region(), null!, out _, out var err2).Should().BeFalse();
        err2.Should().Contain("Region2");
    }

    [Fact]
    public void CreatePreviewCanvasPlan_WithExtremeCoordinates_ShouldClampToMaxWithoutOverflow()
    {
        var r1 = new Region([
            new RunLength(int.MinValue + 10, int.MinValue + 10, int.MinValue + 20)
        ]);
        var r2 = new Region([
            new RunLength(int.MaxValue - 10, int.MaxValue - 20, int.MaxValue - 10)
        ]);

        var plan = RegionDifferenceCore.CreatePreviewCanvasPlan(r1, r2);

        plan.Width.Should().Be(RegionDifferenceCore.MaxPreviewCanvasWidth);
        plan.Height.Should().Be(RegionDifferenceCore.MaxPreviewCanvasHeight);
        plan.IsClipped.Should().BeTrue();
        plan.OffsetX.Should().Be(RegionDifferenceCore.PreviewPaddingPx - (long)(int.MinValue + 10));
        plan.OffsetY.Should().Be(RegionDifferenceCore.PreviewPaddingPx - (long)(int.MinValue + 10));
    }

    [Fact]
    public void CreatePreviewCanvasPlan_WithEmptyRegions_ShouldReturnMinimumSize()
    {
        var plan = RegionDifferenceCore.CreatePreviewCanvasPlan(new Region(), new Region(), new Region());

        plan.Width.Should().Be(RegionDifferenceCore.MinPreviewCanvasWidth);
        plan.Height.Should().Be(RegionDifferenceCore.MinPreviewCanvasHeight);
        plan.IsClipped.Should().BeFalse();
    }

    [Fact]
    public void TryClipRunToViewport_ShouldClipAndRejectOutOfBoundsWithLongArithmetic()
    {
        long offsetX = 20L - (int.MinValue + 10);
        long offsetY = 20L - (int.MinValue + 10);

        var visibleRun = new RunLength(int.MinValue + 10, int.MinValue + 10, int.MinValue + 5000);
        RegionDifferenceCore.TryClipRunToViewport(
            visibleRun,
            offsetX,
            offsetY,
            RegionDifferenceCore.MaxPreviewCanvasWidth,
            RegionDifferenceCore.MaxPreviewCanvasHeight,
            out var destY,
            out var destStartX,
            out var destEndX).Should().BeTrue();

        destY.Should().Be(20);
        destStartX.Should().Be(20);
        destEndX.Should().Be(RegionDifferenceCore.MaxPreviewCanvasWidth - 1);

        var offscreenRun = new RunLength(int.MaxValue - 1, int.MaxValue - 10, int.MaxValue - 1);
        RegionDifferenceCore.TryClipRunToViewport(
            offscreenRun,
            offsetX,
            offsetY,
            RegionDifferenceCore.MaxPreviewCanvasWidth,
            RegionDifferenceCore.MaxPreviewCanvasHeight,
            out _,
            out _,
            out _).Should().BeFalse();
    }

    [Fact]
    public void RegionDifferenceOperator_Metadata_ShouldNotHaveImageContractProviderAndDeclareDependencies()
    {
        var type = typeof(RegionDifferenceOperator);

        type.GetCustomAttributes<OperatorImageContractProviderAttribute>(inherit: false)
            .Should().BeEmpty("RegionDifferenceOperator has no Image input port");

        var meta = type.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false).ToList();
        deps.Should().NotBeEmpty();
        deps.Select(d => d.DependencyType).Should().Contain(typeof(RegionDifferenceCore));
        deps.Select(d => d.SourcePath).Should().Contain("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs");
    }

    private static Region CreateRectangle(int x, int y, int width, int height)
    {
        var runs = new List<RunLength>(height);
        for (int row = y; row < y + height; row++)
        {
            runs.Add(new RunLength(row, x, x + width - 1));
        }

        return new Region(runs);
    }
}
