using System.Diagnostics;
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

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "Stage12Regression")]
public class RegionClosingCoreTests
{
    [Fact]
    public void Metadata_ShouldExposeContractProviderDependenciesAndRequiredPortDescriptions()
    {
        var operatorType = typeof(RegionClosingOperator);

        var contractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(RegionClosingImageContractProvider));

        var depAttrs = operatorType.GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToArray();
        depAttrs.Select(a => a.DependencyType).Should().Contain(new[]
        {
            typeof(RegionClosingCore),
            typeof(RegionClosingImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(OperatorImageDepthHelper)
        });
        depAttrs.Select(a => a.SourcePath).Should().Contain("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs");

        var metaAttr = operatorType.GetCustomAttribute<OperatorMetaAttribute>();
        metaAttr.Should().NotBeNull();
        metaAttr!.Version.Should().Be("1.1.0");

        var inputPorts = operatorType.GetCustomAttributes<InputPortAttribute>().ToArray();
        inputPorts.Should().ContainSingle(p =>
            p.Name == "Region" &&
            p.DataType == PortDataType.Region &&
            p.IsRequired &&
            p.Description != null &&
            p.Description.Contains("Image 或 Contour 不能直接替代", StringComparison.Ordinal));
        inputPorts.Should().ContainSingle(p =>
            p.Name == "Image" &&
            p.DataType == PortDataType.Image &&
            !p.IsRequired &&
            p.Description != null &&
            p.Description.Contains("仅用于参考图和结果可视化", StringComparison.Ordinal));
    }

    [Fact]
    public void ImageContractProvider_ShouldExpose28VariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new RegionClosingImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.RegionClosing, ["Image"], OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(15);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(13);
        contract.Variants.Count(v => v.Verification == ImageContractVerification.Unknown).Should().Be(0);

        foreach (var variant in contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed))
        {
            if (variant.Depth is RegionClosingCore.DepthCv32F or RegionClosingCore.DepthCv64F)
            {
                variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                variant.FailureCode.Should().Be(RegionClosingCore.FailureCodeNonFiniteInput);
            }
            else
            {
                variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.Any);
            }

            variant.Condition.Should().NotContain("MinMax");
            variant.ConversionPolicy.Should().NotContain("MinMax");
            variant.OutputDepthPolicy.Should().NotContain("MinMax");
            variant.DynamicRangePolicy.Should().NotContain("MinMax");
        }

        contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Channels == 2)
            .Should().HaveCount(7)
            .And.OnlyContain(v => v.FailureCode == RegionClosingCore.FailureCodeChannelsUnsupported);

        contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Depth is RegionClosingCore.DepthCv8S or RegionClosingCore.DepthCv32S && v.Channels != 2)
            .Should().HaveCount(6)
            .And.OnlyContain(v => v.FailureCode == RegionClosingCore.FailureCodeDepthUnsupported);

        contract.InputDepthPolicy.Should().NotContain("MinMax");
        contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
        contract.OutputDepthPolicy.Should().NotContain("MinMax");
        contract.DynamicRangePolicy.Should().NotContain("MinMax");
    }

    [Fact]
    public void TryResolveParameters_ShouldParseDefaultsAndValidValues()
    {
        var defaultOp = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        RegionClosingCore.TryResolveParameters(defaultOp, out var defaultParams, out var defaultError).Should().BeTrue();
        defaultError.Should().BeEmpty();
        defaultParams.KernelShape.Should().Be(RegionClosingKernelShape.Rectangle);
        defaultParams.KernelWidth.Should().Be(3);
        defaultParams.KernelHeight.Should().Be(3);

        var customOp = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        customOp.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "ellipse", "enum"));
        customOp.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", "7", "int"));
        customOp.Parameters.Add(TestHelpers.CreateParameter("KernelHeight", 4, "int"));
        RegionClosingCore.TryResolveParameters(customOp, out var customParams, out _).Should().BeTrue();
        customParams.KernelShape.Should().Be(RegionClosingKernelShape.Ellipse);
        customParams.KernelWidth.Should().Be(7);
        customParams.KernelHeight.Should().Be(4);
        customParams.KernelShapeName.Should().Be("Ellipse");

        var crossOp = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        crossOp.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "  CROSS  ", "enum"));
        RegionClosingCore.TryResolveParameters(crossOp, out var crossParams, out _).Should().BeTrue();
        crossParams.KernelShape.Should().Be(RegionClosingKernelShape.Cross);
        crossParams.KernelShapeName.Should().Be("Cross");
    }

    [Theory]
    [InlineData("KernelWidth", 0)]
    [InlineData("KernelWidth", 100)]
    [InlineData("KernelHeight", -1)]
    [InlineData("KernelHeight", 100)]
    [InlineData("KernelWidth", "3.5")]
    [InlineData("KernelHeight", "1,0")]
    [InlineData("KernelWidth", true)]
    [InlineData("KernelHeight", 3.5)]
    [InlineData("KernelHeight", "3.0")]
    [InlineData("KernelShape", "Diamond")]
    [InlineData("KernelShape", 123)]
    public void TryResolveParameters_ShouldRejectInvalidValues(string paramName, object invalidValue)
    {
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter(paramName, invalidValue, "string"));

        RegionClosingCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectDuplicateParametersAndJsonFloat()
    {
        var dupOp = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        dupOp.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 3, "int"));
        dupOp.Parameters.Add(TestHelpers.CreateParameter("kernelwidth", 5, "int"));
        RegionClosingCore.TryResolveParameters(dupOp, out _, out var dupError).Should().BeFalse();
        dupError.Should().Contain("Duplicate");

        using var jsonDoc = JsonDocument.Parse("{\"w\": 3.5}");
        var jsonOp = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        jsonOp.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", jsonDoc.RootElement.GetProperty("w"), "int"));
        RegionClosingCore.TryResolveParameters(jsonOp, out _, out var jsonError).Should().BeFalse();
        jsonError.Should().Contain("strict integer");
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseAndRejectConflicts()
    {
        var region = CreateRectangle(2, 2, 10, 10);
        var inputs = new Dictionary<string, object>
        {
            ["region"] = region,
            ["image"] = "placeholder"
        };

        RegionClosingCore.TryNormalizeInputPorts(inputs, out var hasImage, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        hasImage.Should().BeTrue();
        inputs.Should().ContainKey("Region");
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("region");
        inputs.Should().NotContainKey("image");

        var flowInjected = new Dictionary<string, object>
        {
            ["region"] = region,
            ["KernelShape"] = "Ellipse",
            ["KernelWidth"] = 5,
            ["__spatial_context"] = "ctx"
        };
        RegionClosingCore.TryNormalizeInputPorts(flowInjected, out var flowHasImg, out var flowErr).Should().BeTrue(flowErr);
        flowHasImg.Should().BeFalse();
        flowInjected.Should().ContainKeys("Region", "KernelShape", "KernelWidth", "__spatial_context");

        var conflict = new Dictionary<string, object>
        {
            ["Region"] = region,
            ["region"] = region
        };
        RegionClosingCore.TryNormalizeInputPorts(conflict, out _, out var conflictError).Should().BeFalse();
        conflictError.Should().Contain("Ambiguous");
    }

    [Fact]
    public void TryCloseRegion_ShouldFillSmallHoleAndBridgeNarrowGap()
    {
        var runs = new List<RunLength>();
        // Rectangle [5..15, 5..15] with a 2x2 hole at [9..10, 9..10]
        for (int y = 5; y <= 15; y++)
        {
            if (y is 9 or 10)
            {
                runs.Add(new RunLength(y, 5, 8));
                runs.Add(new RunLength(y, 11, 15));
            }
            else
            {
                runs.Add(new RunLength(y, 5, 15));
            }
        }
        // Second rectangle separated by a 2-pixel horizontal gap at x=16,17
        for (int y = 5; y <= 15; y++)
        {
            runs.Add(new RunLength(y, 18, 24));
        }

        var region = new Region(runs).MergeAdjacentRuns();
        var parameters = new RegionClosingParameters(RegionClosingKernelShape.Rectangle, 5, 5);

        RegionClosingCore.TryCloseRegion(region, parameters, out var closed, out var error).Should().BeTrue();
        error.Should().BeEmpty();

        closed.ContainsPoint(9, 9).Should().BeTrue();
        closed.ContainsPoint(10, 10).Should().BeTrue();
        closed.ContainsPoint(16, 10).Should().BeTrue();
        closed.ContainsPoint(17, 10).Should().BeTrue();
        closed.Area.Should().Be(20 * 11);
    }

    [Fact]
    public void TryCloseRegion_WithEmptyRegion_ShouldReturnEmpty()
    {
        var parameters = new RegionClosingParameters(RegionClosingKernelShape.Rectangle, 3, 3);
        RegionClosingCore.TryCloseRegion(new Region(), parameters, out var closed, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        closed.IsEmpty.Should().BeTrue();
        closed.Area.Should().Be(0);
    }

    [Fact]
    public void TryCloseRegion_WithUnsortedAndOverlappingRuns_ShouldProduceCanonicalResult()
    {
        var messy = new Region([
            new RunLength(10, 15, 20),
            new RunLength(10, 10, 16), // overlaps with [15, 20]
            new RunLength(9, 10, 20),
            new RunLength(11, 10, 12),
            new RunLength(11, 14, 20) // 1px hole at x=13
        ]);
        var parameters = new RegionClosingParameters(RegionClosingKernelShape.Rectangle, 3, 3);

        RegionClosingCore.TryCloseRegion(messy, parameters, out var closed, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        closed.ContainsPoint(13, 11).Should().BeTrue();
        closed.Area.Should().Be(33);
    }

    [Fact]
    public void TryCloseRegion_WithLargeSparseCoordinates_ShouldCompleteFastWithoutOom()
    {
        var sparse = new Region([
            new RunLength(0, 0, 2),
            new RunLength(100_000, 100_000, 100_002)
        ]);
        var parameters = new RegionClosingParameters(RegionClosingKernelShape.Rectangle, 5, 5);

        var sw = Stopwatch.StartNew();
        RegionClosingCore.TryCloseRegion(sparse, parameters, out var closed, out var error).Should().BeTrue();
        sw.Stop();

        error.Should().BeEmpty();
        closed.Area.Should().Be(6);
        sw.ElapsedMilliseconds.Should().BeLessThan(1000);
    }

    [Theory]
    [InlineData(RegionClosingKernelShape.Rectangle, 1, 1)]
    [InlineData(RegionClosingKernelShape.Rectangle, 2, 2)]
    [InlineData(RegionClosingKernelShape.Rectangle, 2, 4)]
    [InlineData(RegionClosingKernelShape.Rectangle, 3, 3)]
    [InlineData(RegionClosingKernelShape.Rectangle, 3, 5)]
    [InlineData(RegionClosingKernelShape.Rectangle, 5, 7)]
    [InlineData(RegionClosingKernelShape.Ellipse, 1, 1)]
    [InlineData(RegionClosingKernelShape.Ellipse, 2, 2)]
    [InlineData(RegionClosingKernelShape.Ellipse, 2, 4)]
    [InlineData(RegionClosingKernelShape.Ellipse, 3, 3)]
    [InlineData(RegionClosingKernelShape.Ellipse, 3, 5)]
    [InlineData(RegionClosingKernelShape.Ellipse, 5, 7)]
    [InlineData(RegionClosingKernelShape.Cross, 1, 1)]
    [InlineData(RegionClosingKernelShape.Cross, 2, 2)]
    [InlineData(RegionClosingKernelShape.Cross, 2, 4)]
    [InlineData(RegionClosingKernelShape.Cross, 3, 3)]
    [InlineData(RegionClosingKernelShape.Cross, 3, 5)]
    [InlineData(RegionClosingKernelShape.Cross, 5, 7)]
    public void TryCloseRegion_ShouldSatisfyAxiomsAndMatchNaivePointOracle(
        RegionClosingKernelShape shape,
        int width,
        int height)
    {
        var regionA = CreateComplexTestRegion();
        var regionC = CreateSupersetTestRegion(regionA);
        var parameters = new RegionClosingParameters(shape, width, height);

        RegionClosingCore.TryCloseRegion(regionA, parameters, out var closedA, out var errorA).Should().BeTrue();
        errorA.Should().BeEmpty();

        // 1. Exact equivalence against naive set-theoretic (A ⊕ B) ⊖ B oracle.
        var spans = RegionClosingCore.BuildKernelRowSpans(shape, width, height);
        var expected = NaiveClose(regionA, spans);
        closedA.RunLengths.Should().Equal(expected.RunLengths);

        // 2. Extensivity: every pixel in A must belong to Close(A, B).
        foreach (var run in regionA.RunLengths)
        {
            for (int x = run.StartX; x <= run.EndX; x++)
            {
                closedA.ContainsPoint(x, run.Y).Should().BeTrue($"({x}, {run.Y}) must be in Close(A, B) for extensivity");
            }
        }

        // 3. Monotonicity: A ⊆ C => Close(A, B) ⊆ Close(C, B).
        RegionClosingCore.TryCloseRegion(regionC, parameters, out var closedC, out var errorC).Should().BeTrue();
        errorC.Should().BeEmpty();
        foreach (var run in closedA.RunLengths)
        {
            for (int x = run.StartX; x <= run.EndX; x++)
            {
                closedC.ContainsPoint(x, run.Y).Should().BeTrue($"({x}, {run.Y}) must be in Close(C, B) for monotonicity");
            }
        }

        // 4. Idempotence: Close(Close(A, B), B) == Close(A, B).
        RegionClosingCore.TryCloseRegion(closedA, parameters, out var reclosed, out var reError).Should().BeTrue();
        reError.Should().BeEmpty();
        reclosed.RunLengths.Should().Equal(closedA.RunLengths);
    }

    [Fact]
    public void TryCloseRegion_NearIntMaxCoordinate_ShouldFailClosedWithoutOverflow()
    {
        var extreme = new Region([new RunLength(int.MaxValue - 1, int.MaxValue - 1, int.MaxValue)]);
        var parameters = new RegionClosingParameters(RegionClosingKernelShape.Rectangle, 5, 5);

        RegionClosingCore.TryCloseRegion(extreme, parameters, out _, out var error).Should().BeFalse();
        error.Should().Contain("overflows Int32");
    }

    [Fact]
    public void CanvasPlanAndViewportClipping_ShouldClampLargeRegionsAndHandleExtremeNegativeCoords()
    {
        var hugeRegion = new Region([
            new RunLength(100, 50, 55),
            new RunLength(12000, 10000, 10010)
        ]);

        var plan = RegionClosingCore.CreatePreviewCanvasPlan(hugeRegion);
        plan.Width.Should().Be(RegionClosingCore.MaxPreviewCanvasWidth);
        plan.Height.Should().Be(RegionClosingCore.MaxPreviewCanvasHeight);
        plan.IsClipped.Should().BeTrue();

        var crossing = new RunLength(5, -3, 15);
        RegionClosingCore.TryClipRunToViewport(crossing, 0, 0, 10, 10, out var destY, out var startX, out var endX).Should().BeTrue();
        destY.Should().Be(5);
        startX.Should().Be(0);
        endX.Should().Be(9);

        var outside = new RunLength(10, 0, 5);
        RegionClosingCore.TryClipRunToViewport(outside, 0, 0, 10, 10, out _, out _, out _).Should().BeFalse();

        // Extreme negative coordinates near int.MinValue must not overflow OffsetX/OffsetY.
        var extremeNegRun = new RunLength(-2_147_483_640, -2_147_483_640, -2_147_483_630);
        var extremeNegRegion = new Region([extremeNegRun]);
        var extremePlan = RegionClosingCore.CreatePreviewCanvasPlan(extremeNegRegion);
        extremePlan.OffsetX.Should().BeGreaterThan(int.MaxValue);
        RegionClosingCore.TryClipRunToViewport(
            extremeNegRun,
            extremePlan.OffsetX,
            extremePlan.OffsetY,
            extremePlan.Width,
            extremePlan.Height,
            out var negDestY,
            out var negStartX,
            out var negEndX).Should().BeTrue();
        negDestY.Should().Be(RegionClosingCore.PreviewPaddingPx);
        negStartX.Should().Be(RegionClosingCore.PreviewPaddingPx);
        negEndX.Should().Be(RegionClosingCore.PreviewPaddingPx + 10);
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

    private static Region CreateComplexTestRegion()
    {
        var runs = new List<RunLength>();
        // Block with an interior hole.
        for (int y = 4; y <= 14; y++)
        {
            if (y is 8 or 9)
            {
                runs.Add(new RunLength(y, 6, 9));
                runs.Add(new RunLength(y, 12, 16));
            }
            else
            {
                runs.Add(new RunLength(y, 6, 16));
            }
        }
        // Adjacent block separated by a narrow gap.
        for (int y = 6; y <= 14; y++)
        {
            runs.Add(new RunLength(y, 19, 25));
        }
        // Diagonal feature to test non-rectangular kernels.
        runs.Add(new RunLength(16, 10, 12));
        runs.Add(new RunLength(17, 13, 15));
        return new Region(runs).MergeAdjacentRuns();
    }

    private static Region CreateSupersetTestRegion(Region subset)
    {
        var runs = new List<RunLength>(subset.RunLengths);
        runs.Add(new RunLength(5, 17, 18));
        runs.Add(new RunLength(18, 10, 16));
        return new Region(runs).MergeAdjacentRuns();
    }

    private static Region NaiveClose(Region region, RegionClosingRowSpan[] spans)
    {
        var offsets = new List<(int dx, int dy)>();
        foreach (var span in spans)
        {
            for (int dx = span.DxMin; dx <= span.DxMax; dx++)
            {
                offsets.Add((dx, span.Dy));
            }
        }

        // Dilation: D = { a + b | a in A, b in B }
        var dilated = new HashSet<(int x, int y)>();
        foreach (var run in region.RunLengths)
        {
            for (int x = run.StartX; x <= run.EndX; x++)
            {
                foreach (var (dx, dy) in offsets)
                {
                    dilated.Add((x + dx, run.Y + dy));
                }
            }
        }

        if (dilated.Count == 0)
        {
            return new Region();
        }

        // Dual Erosion: C = { p | p + B subseteq D }
        var closed = new HashSet<(int x, int y)>();
        int minX = dilated.Min(p => p.x);
        int maxX = dilated.Max(p => p.x);
        int minY = dilated.Min(p => p.y);
        int maxY = dilated.Max(p => p.y);

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                bool allInside = true;
                foreach (var (dx, dy) in offsets)
                {
                    if (!dilated.Contains((x + dx, y + dy)))
                    {
                        allInside = false;
                        break;
                    }
                }
                if (allInside)
                {
                    closed.Add((x, y));
                }
            }
        }

        if (closed.Count == 0)
        {
            return new Region();
        }

        var runs = new List<RunLength>();
        foreach (var group in closed.GroupBy(p => p.y).OrderBy(g => g.Key))
        {
            var xs = group.Select(p => p.x).OrderBy(x => x).ToList();
            int start = xs[0];
            int prev = start;
            for (int i = 1; i < xs.Count; i++)
            {
                if (xs[i] > prev + 1)
                {
                    runs.Add(new RunLength(group.Key, start, prev));
                    start = xs[i];
                }
                prev = xs[i];
            }
            runs.Add(new RunLength(group.Key, start, prev));
        }

        return new Region(runs);
    }
}
