using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "Stage12Regression")]
public class RegionUnionCoreTests
{
    [Fact]
    public void TryValidateParameters_WithNoParameters_ShouldSucceed()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);

        var ok = RegionUnionCore.TryValidateParameters(op, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
    }

    [Fact]
    public void TryValidateParameters_WithNullOperator_ShouldFailClosed()
    {
        var ok = RegionUnionCore.TryValidateParameters(null!, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("required");
    }

    [Fact]
    public void TryValidateParameters_WithUnknownParameter_ShouldFailClosed()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Unexpected", 42, "int"));

        var ok = RegionUnionCore.TryValidateParameters(op, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Unexpected");
    }

    [Fact]
    public void TryValidateParameters_WithDuplicateParameter_ShouldFailClosed()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Extra", 1, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("extra", 2, "int"));

        var ok = RegionUnionCore.TryValidateParameters(op, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Duplicate");
    }

    [Fact]
    public void TryResolveInputs_WithNullDictionary_ShouldFailClosed()
    {
        var ok = RegionUnionCore.TryResolveInputs(null, out _, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Region1 required");
    }

    [Fact]
    public void TryResolveInputs_WithCaseInsensitivePorts_ShouldResolve()
    {
        var r1 = CreateRectangle(0, 0, 4, 4);
        var r2 = CreateRectangle(2, 2, 4, 4);
        var inputs = new Dictionary<string, object>
        {
            ["region1"] = r1,
            ["REGION2"] = r2
        };

        var ok = RegionUnionCore.TryResolveInputs(inputs, out var out1, out var out2, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        out1.Should().BeSameAs(r1);
        out2.Should().BeSameAs(r2);
    }

    [Fact]
    public void TryResolveInputs_WithFrameworkInjectedContextEntries_ShouldSucceed()
    {
        var r1 = new Region([new RunLength(1, 1, 3)]);
        var r2 = new Region([new RunLength(1, 4, 6)]);
        var inputs = new Dictionary<string, object>
        {
            ["Region1"] = r1,
            ["Region2"] = r2,
            ["__spatial_context"] = "ctx"
        };

        var ok = RegionUnionCore.TryResolveInputs(inputs, out var out1, out var out2, out var error);

        ok.Should().BeTrue(error);
        out1.Should().BeSameAs(r1);
        out2.Should().BeSameAs(r2);
    }

    [Fact]
    public void TryResolveInputs_WithCaseCollisionOnRegion1_ShouldFailClosed()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Region1"] = new Region(),
            ["region1"] = new Region(),
            ["Region2"] = new Region()
        };

        var ok = RegionUnionCore.TryResolveInputs(inputs, out _, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Ambiguous");
    }

    [Fact]
    public void TryResolveInputs_WithCaseCollisionOnRegion2_ShouldFailClosed()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Region1"] = new Region(),
            ["Region2"] = new Region(),
            ["region2"] = new Region()
        };

        var ok = RegionUnionCore.TryResolveInputs(inputs, out _, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Ambiguous");
    }

    [Fact]
    public void TryResolveInputs_MissingRegion1OrRegion2_ShouldFailClosedWithExpectedMessage()
    {
        var missing1 = RegionUnionCore.TryResolveInputs(
            new Dictionary<string, object> { ["Region2"] = new Region() },
            out _, out _, out var err1);
        var missing2 = RegionUnionCore.TryResolveInputs(
            new Dictionary<string, object> { ["Region1"] = new Region() },
            out _, out _, out var err2);

        missing1.Should().BeFalse();
        err1.Should().Contain("Region1 required");
        missing2.Should().BeFalse();
        err2.Should().Contain("Region2 required");
    }

    [Theory]
    [InlineData("string")]
    [InlineData("int")]
    [InlineData("contour")]
    [InlineData("null")]
    public void TryResolveInputs_WithNonRegionForRegion1_ShouldFailClosed(string kind)
    {
        object badValue = kind switch
        {
            "string" => "not-a-region",
            "int" => 123,
            "contour" => new ContourStub(),
            _ => null!
        };

        var inputs = new Dictionary<string, object>
        {
            ["Region1"] = badValue,
            ["Region2"] = new Region()
        };

        var ok = RegionUnionCore.TryResolveInputs(inputs, out _, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Region1 required");
    }

    [Fact]
    public void TryResolveInputs_WithNonRegionForRegion2_ShouldFailClosed()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Region1"] = new Region(),
            ["Region2"] = new ContourStub()
        };

        var ok = RegionUnionCore.TryResolveInputs(inputs, out _, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Region2 required");
        error.Should().Contain(nameof(ContourStub));
    }

    [Fact]
    public void TryNormalizeRuns_ShouldIgnoreDegenerateRunsAndDeduplicateOverlaps()
    {
        var region = new Region([
            new RunLength(5, 10, 5), // degenerate (EndX < StartX)
            new RunLength(2, 5, 10),
            new RunLength(2, 1, 6),
            new RunLength(2, 11, 14), // adjacent to [1, 10]
            new RunLength(2, 20, 22)
        ]);

        var ok = RegionUnionCore.TryNormalizeRuns(region, out var normalized, out var area, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        normalized.Should().Equal(
            new RunLength(2, 1, 14),
            new RunLength(2, 20, 22));
        area.Should().Be(14 + 3);
    }

    [Fact]
    public void TryComputeUnion_ShouldMergeOverlappingAdjacentAndSeparateRuns()
    {
        var r1 = new Region([
            new RunLength(0, 0, 4),
            new RunLength(0, 10, 12),
            new RunLength(2, 5, 7)
        ]);
        var r2 = new Region([
            new RunLength(0, 5, 7),  // adjacent to [0, 4]
            new RunLength(0, 11, 15), // overlapping [10, 12]
            new RunLength(1, 0, 2)
        ]);

        var ok = RegionUnionCore.TryComputeUnion(r1, r2, out var result, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        result.Region.RunLengths.Should().Equal(
            new RunLength(0, 0, 7),
            new RunLength(0, 10, 15),
            new RunLength(1, 0, 2),
            new RunLength(2, 5, 7));
        result.Area.Should().Be(8 + 6 + 3 + 3);
        result.Region1Area.Should().Be(5 + 3 + 3);
        result.Region2Area.Should().Be(3 + 5 + 3);
    }

    [Fact]
    public void TryComputeUnion_AtIntMaxValueBoundary_ShouldNotOverflowAndMergeWrongly()
    {
        // Classic bug: current.EndX + 1 overflows int.MaxValue -> int.MinValue
        var r1 = new Region([new RunLength(0, int.MaxValue - 2, int.MaxValue)]);
        var r2 = new Region([new RunLength(0, int.MinValue, int.MinValue + 2)]);

        var ok = RegionUnionCore.TryComputeUnion(r1, r2, out var result, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        result.Region.RunLengths.Should().HaveCount(2);
        result.Region.RunLengths[0].Should().Be(new RunLength(0, int.MinValue, int.MinValue + 2));
        result.Region.RunLengths[1].Should().Be(new RunLength(0, int.MaxValue - 2, int.MaxValue));
        result.Area.Should().Be(6);
    }

    [Fact]
    public void TryComputeUnion_WithAdjacentRunsAtIntMinValue_ShouldMergeSafely()
    {
        var r1 = new Region([new RunLength(int.MinValue, int.MinValue, int.MinValue + 1)]);
        var r2 = new Region([new RunLength(int.MinValue, int.MinValue + 2, int.MinValue + 4)]);

        var ok = RegionUnionCore.TryComputeUnion(r1, r2, out var result, out var error);

        ok.Should().BeTrue();
        error.Should().BeEmpty();
        result.Region.RunLengths.Should().Equal(new RunLength(int.MinValue, int.MinValue, int.MinValue + 4));
        result.Area.Should().Be(5);
    }

    [Fact]
    public void TryComputeUnion_WhenAreaExceedsIntMaxValue_ShouldFailClosedWithOverflowMessage()
    {
        var huge1 = new Region([new RunLength(0, 0, int.MaxValue - 1)]);
        var huge2 = new Region([new RunLength(1, 0, 10)]);

        var ok = RegionUnionCore.TryComputeUnion(huge1, huge2, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Int32.MaxValue");
    }

    [Fact]
    public void TryNormalizeRuns_WhenSingleRunExceedsIntMaxValue_ShouldFailClosed()
    {
        var fullSpan = new Region([new RunLength(0, int.MinValue, int.MaxValue)]);

        var ok = RegionUnionCore.TryNormalizeRuns(fullSpan, out _, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Int32.MaxValue");
    }

    [Fact]
    public void TryComputeUnion_ShouldSatisfyCommutativity()
    {
        var a = CreateRectangle(10, 10, 15, 12);
        var b = CreateRectangle(18, 15, 14, 10);

        RegionUnionCore.TryComputeUnion(a, b, out var ab, out _).Should().BeTrue();
        RegionUnionCore.TryComputeUnion(b, a, out var ba, out _).Should().BeTrue();

        ab.Region.RunLengths.Should().Equal(ba.Region.RunLengths);
        ab.Area.Should().Be(ba.Area);
    }

    [Fact]
    public void TryComputeUnion_ShouldSatisfyAssociativity()
    {
        var a = CreateRectangle(0, 0, 10, 8);
        var b = CreateRectangle(6, 4, 10, 8);
        var c = CreateRectangle(14, 2, 6, 12);

        RegionUnionCore.TryComputeUnion(a, b, out var ab, out _).Should().BeTrue();
        RegionUnionCore.TryComputeUnion(ab.Region, c, out var abThenC, out _).Should().BeTrue();

        RegionUnionCore.TryComputeUnion(b, c, out var bc, out _).Should().BeTrue();
        RegionUnionCore.TryComputeUnion(a, bc.Region, out var aThenBC, out _).Should().BeTrue();

        abThenC.Region.RunLengths.Should().Equal(aThenBC.Region.RunLengths);
        abThenC.Area.Should().Be(aThenBC.Area);
    }

    [Fact]
    public void TryComputeUnion_ShouldSatisfyIdempotenceAndEmptyIdentity()
    {
        var a = new Region([
            new RunLength(1, 2, 5),
            new RunLength(1, 8, 10),
            new RunLength(2, 2, 10)
        ]);
        var empty = new Region();

        RegionUnionCore.TryComputeUnion(a, a, out var aa, out _).Should().BeTrue();
        RegionUnionCore.TryComputeUnion(a, empty, out var aEmpty, out _).Should().BeTrue();
        RegionUnionCore.TryComputeUnion(empty, a, out var emptyA, out _).Should().BeTrue();

        aa.Region.RunLengths.Should().Equal(a.RunLengths);
        aa.Area.Should().Be(a.Area);
        aEmpty.Region.RunLengths.Should().Equal(a.RunLengths);
        emptyA.Region.RunLengths.Should().Equal(a.RunLengths);
    }

    [Fact]
    public void TryComputeUnion_ShouldSatisfyInclusionExclusionAreaIdentity()
    {
        var a = CreateRectangle(10, 10, 20, 20);
        var b = CreateRectangle(20, 18, 20, 20);
        int intersectionArea = 10 * 12;

        RegionUnionCore.TryComputeUnion(a, b, out var union, out _).Should().BeTrue();

        union.Area.Should().Be(a.Area + b.Area - intersectionArea);
        union.Region1Area.Should().Be(a.Area);
        union.Region2Area.Should().Be(b.Area);
    }

    [Fact]
    public void CreatePreviewCanvasPlan_WithEmptyRegion_ShouldReturnDefaultMinCanvas()
    {
        var plan = RegionUnionCore.CreatePreviewCanvasPlan(new Region());

        plan.Width.Should().Be(RegionUnionCore.MinPreviewCanvasWidth);
        plan.Height.Should().Be(RegionUnionCore.MinPreviewCanvasHeight);
        plan.OffsetX.Should().Be(0);
        plan.OffsetY.Should().Be(0);
        plan.IsClipped.Should().BeFalse();
    }

    [Fact]
    public void CreatePreviewCanvasPlan_WithFarApartRegions_ShouldClampTo4096WithoutOom()
    {
        var r1 = CreateRectangle(0, 0, 10, 10);
        var r2 = CreateRectangle(1_000_000, 1_000_000, 10, 10);

        var ok = RegionUnionCore.TryComputeUnion(r1, r2, out var union, out var error);
        ok.Should().BeTrue();
        error.Should().BeEmpty();
        union.Area.Should().Be(200);

        var plan = RegionUnionCore.CreatePreviewCanvasPlan(union.Region);
        plan.Width.Should().Be(RegionUnionCore.MaxPreviewCanvasWidth);
        plan.Height.Should().Be(RegionUnionCore.MaxPreviewCanvasHeight);
        plan.IsClipped.Should().BeTrue();
        plan.OffsetX.Should().Be(RegionUnionCore.PreviewPaddingPx);
        plan.OffsetY.Should().Be(RegionUnionCore.PreviewPaddingPx);
    }

    [Fact]
    public void CreatePreviewCanvasPlan_WithIntMinValueCoordinates_ShouldNotOverflowOffset()
    {
        var r = new Region([
            new RunLength(int.MinValue, int.MinValue, int.MinValue + 5),
            new RunLength(int.MaxValue, int.MaxValue - 5, int.MaxValue)
        ]);

        var plan = RegionUnionCore.CreatePreviewCanvasPlan(r);

        plan.Width.Should().Be(RegionUnionCore.MaxPreviewCanvasWidth);
        plan.Height.Should().Be(RegionUnionCore.MaxPreviewCanvasHeight);
        plan.IsClipped.Should().BeTrue();
        plan.OffsetX.Should().Be((long)RegionUnionCore.PreviewPaddingPx - int.MinValue);
        plan.OffsetY.Should().Be((long)RegionUnionCore.PreviewPaddingPx - int.MinValue);
    }

    [Fact]
    public void TryClipRunToViewport_ShouldClipAndRejectOutOfBoundsAndDegenerateRuns()
    {
        var okPartial = RegionUnionCore.TryClipRunToViewport(
            new RunLength(10, -5, 15),
            offsetX: 2,
            offsetY: 3,
            canvasWidth: 10,
            canvasHeight: 20,
            out var destY,
            out var startX,
            out var endX);

        okPartial.Should().BeTrue();
        destY.Should().Be(13);
        startX.Should().Be(0);
        endX.Should().Be(9);

        RegionUnionCore.TryClipRunToViewport(
            new RunLength(50, 0, 5), 0, 0, 10, 20, out _, out _, out _)
            .Should().BeFalse();

        RegionUnionCore.TryClipRunToViewport(
            new RunLength(5, 10, 5), 0, 0, 10, 20, out _, out _, out _)
            .Should().BeFalse();
    }

    [Fact]
    public void RegionUnionOperator_Metadata_ShouldNotDeclareImageContractProvider()
    {
        var opType = typeof(RegionUnionOperator);

        opType.GetCustomAttribute<OperatorImageContractProviderAttribute>().Should().BeNull();
        opType.GetCustomAttribute<OperatorMetaAttribute>()!.Version.Should().Be("1.1.0");
        var deps = opType.GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToArray();
        deps.Should().NotBeEmpty();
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

    private sealed class ContourStub
    {
    }
}
