using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "Stage12Regression")]
public class RegionSkeletonCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderAndGenerationDependencies()
    {
        var type = typeof(RegionSkeletonOperator);

        var contractAttr = type.GetCustomAttributes(typeof(OperatorImageContractProviderAttribute), false)
            .Cast<OperatorImageContractProviderAttribute>()
            .Single();
        contractAttr.ProviderType.Should().Be(typeof(RegionSkeletonImageContractProvider));

        var deps = type.GetCustomAttributes(typeof(OperatorGenerationDependencyAttribute), false)
            .Cast<OperatorGenerationDependencyAttribute>()
            .ToArray();

        deps.Should().Contain(d => d.SourcePath == "ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs");
        var depTypes = deps.Select(d => d.DependencyType).Where(t => t is not null).ToArray();
        depTypes.Should().Contain(typeof(RegionSkeletonCore));
        depTypes.Should().Contain(typeof(RegionSkeletonImageContractProvider));
        depTypes.Should().Contain(typeof(ImageContractVariantFactory));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        depTypes.Should().Contain(typeof(OperatorImageDepthHelper));

        var inputPorts = type.GetCustomAttributes(typeof(InputPortAttribute), false)
            .Cast<InputPortAttribute>()
            .ToArray();
        inputPorts.Should().ContainSingle(p => p.Name == "Region" && p.DataType == PortDataType.Region && p.IsRequired);
        inputPorts.Should().ContainSingle(p => p.Name == "Image" && p.DataType == PortDataType.Image && !p.IsRequired);

        var outputPorts = type.GetCustomAttributes(typeof(OutputPortAttribute), false)
            .Cast<OutputPortAttribute>()
            .ToArray();
        outputPorts.Should().ContainSingle(p => p.Name == "Region" && p.DataType == PortDataType.Region);
        outputPorts.Should().ContainSingle(p => p.Name == "Image" && p.DataType == PortDataType.Image);
        outputPorts.Should().ContainSingle(p => p.Name == "SkeletonLength" && p.DataType == PortDataType.Integer);
        outputPorts.Should().ContainSingle(p => p.Name == "EndPoints" && p.DataType == PortDataType.Integer);
        outputPorts.Should().ContainSingle(p => p.Name == "BranchPoints" && p.DataType == PortDataType.Integer);
    }

    [Fact]
    public void ImageContractProvider_ShouldReturnExact28VariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new RegionSkeletonImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.RegionSkeleton,
            ["Image"],
            OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(15);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(13);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Unknown).Should().Be(0);

        foreach (var depth in new[] { "CV_32F", "CV_64F" })
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                var variant = contract.Variants.Single(v => v.Depth == depth && v.Channels == ch);
                variant.Admission.Should().Be(ImageContractAdmission.Allowed);
                variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                variant.FailureCode.Should().Be(RegionSkeletonCore.FailureCodeNonFiniteInput);
            }
        }

        foreach (var depth in new[] { "CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F" })
        {
            var c2 = contract.Variants.Single(v => v.Depth == depth && v.Channels == 2);
            c2.Admission.Should().Be(ImageContractAdmission.Rejected);
            c2.FailureCode.Should().Be(
                depth is "CV_8S" or "CV_32S"
                    ? RegionSkeletonCore.FailureCodeDepthUnsupported
                    : RegionSkeletonCore.FailureCodeChannelsUnsupported);
        }

        contract.InputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.OutputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");
        foreach (var variant in contract.Variants)
        {
            variant.Condition.Should().NotContainEquivalentOf("MinMax");
            variant.ConversionPolicy.Should().NotContainEquivalentOf("MinMax");
            variant.OutputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
            variant.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");
        }
    }

    [Fact]
    public void TryResolveParameters_ShouldAcceptDefaultsAndValidValues()
    {
        var defaultOp = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        RegionSkeletonCore.TryResolveParameters(defaultOp, out var defaultParams, out var err).Should().BeTrue(err);
        defaultParams.MaxIterations.Should().Be(100);
        defaultParams.PreserveTopology.Should().BeTrue();

        var customOp = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        customOp.Parameters.Add(TestHelpers.CreateParameter("MaxIterations", "250", "int"));
        customOp.Parameters.Add(TestHelpers.CreateParameter("PreserveTopology", "false", "bool"));
        RegionSkeletonCore.TryResolveParameters(customOp, out var customParams, out err).Should().BeTrue(err);
        customParams.MaxIterations.Should().Be(250);
        customParams.PreserveTopology.Should().BeFalse();

        using var doc = JsonDocument.Parse("{\"iters\": 42, \"topo\": false}");
        var jsonOp = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        jsonOp.Parameters.Add(TestHelpers.CreateParameter("MaxIterations", doc.RootElement.GetProperty("iters").Clone(), "int"));
        jsonOp.Parameters.Add(TestHelpers.CreateParameter("PreserveTopology", doc.RootElement.GetProperty("topo").Clone(), "bool"));
        RegionSkeletonCore.TryResolveParameters(jsonOp, out var jsonParams, out err).Should().BeTrue(err);
        jsonParams.MaxIterations.Should().Be(42);
        jsonParams.PreserveTopology.Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1001)]
    [InlineData("1,000")]
    [InlineData("10.0")]
    [InlineData("10.5")]
    [InlineData(true)]
    [InlineData(12.3)]
    public void TryResolveParameters_ShouldRejectInvalidMaxIterations(object invalidValue)
    {
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MaxIterations", invalidValue, "int"));

        RegionSkeletonCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData("yes")]
    [InlineData("invalid")]
    public void TryResolveParameters_ShouldRejectInvalidPreserveTopology(object invalidValue)
    {
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("PreserveTopology", invalidValue, "bool"));

        RegionSkeletonCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectDuplicateCaseInsensitiveParameters()
    {
        var op = new Operator("RegionSkeleton", OperatorType.RegionSkeleton, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MaxIterations", 50, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("maxiterations", 60, "int"));

        RegionSkeletonCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("Duplicate");
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseInPlaceAndRejectDuplicates()
    {
        var region = new Region();
        var inputs = new Dictionary<string, object> { ["region"] = region };
        RegionSkeletonCore.TryNormalizeInputPorts(inputs, out var err).Should().BeTrue(err);
        inputs.Should().ContainKey("Region").And.NotContainKey("region");

        var bothInputs = new Dictionary<string, object> { ["REGION"] = region, ["image"] = new object() };
        RegionSkeletonCore.TryNormalizeInputPorts(bothInputs, out err).Should().BeTrue(err);
        bothInputs.Should().ContainKey("Region").And.ContainKey("Image");

        var conflicting = new Dictionary<string, object> { ["Region"] = region, ["region"] = region };
        RegionSkeletonCore.TryNormalizeInputPorts(conflicting, out err).Should().BeFalse();
        err.Should().Contain("Ambiguous");
    }

    [Fact]
    public void TryComputeSkeleton_WithEmptyRegion_ShouldReturnEmptyResult()
    {
        var ok = RegionSkeletonCore.TryComputeSkeleton(
            new Region(),
            new RegionSkeletonParameters(100, true),
            out var result,
            out var error);

        ok.Should().BeTrue(error);
        result.SkeletonRegion.IsEmpty.Should().BeTrue();
        result.SkeletonLength.Should().Be(0);
        result.EndPoints.Should().BeEmpty();
        result.BranchPoints.Should().BeEmpty();
        result.OriginalArea.Should().Be(0);
        result.ReductionRatio.Should().Be(0.0);
        result.Converged.Should().BeTrue();
    }

    [Fact]
    public void TryComputeSkeleton_WithThinHorizontalLine_ShouldPreserveRunsAndEndpoints()
    {
        var region = new Region([new RunLength(20, 10, 30)]);
        var ok = RegionSkeletonCore.TryComputeSkeleton(
            region,
            new RegionSkeletonParameters(100, true),
            out var result,
            out var error);

        ok.Should().BeTrue(error);
        result.SkeletonRegion.RunLengths.Should().Equal(region.RunLengths);
        result.SkeletonLength.Should().Be(21);
        result.EndPoints.Should().HaveCount(2);
        result.BranchPoints.Should().BeEmpty();
        result.Converged.Should().BeTrue();
    }

    [Fact]
    public void TryComputeSkeleton_WithOffsetThickCross_ShouldStayConnectedAndHaveBranchPoints()
    {
        var region = BuildThickCross(verticalX: 58, verticalY: 32, verticalW: 12, verticalH: 58, horizontalX: 38, horizontalY: 52, horizontalW: 52, horizontalH: 12);
        var ok = RegionSkeletonCore.TryComputeSkeleton(
            region,
            new RegionSkeletonParameters(100, true),
            out var result,
            out var error);

        ok.Should().BeTrue(error);
        result.SkeletonLength.Should().BeGreaterThan(0).And.BeLessThan(region.Area);
        result.BranchPoints.Should().NotBeEmpty();
        result.SkeletonRegion.BoundingBox.X.Should().BeGreaterThanOrEqualTo(region.BoundingBox.X);
        result.SkeletonRegion.BoundingBox.Y.Should().BeGreaterThanOrEqualTo(region.BoundingBox.Y);
        result.SkeletonRegion.BoundingBox.Right.Should().BeLessThanOrEqualTo(region.BoundingBox.Right);
        result.SkeletonRegion.BoundingBox.Bottom.Should().BeLessThanOrEqualTo(region.BoundingBox.Bottom);
        CountEightConnectedComponents(result.SkeletonRegion).Should().Be(1);
    }

    [Fact]
    public void TryComputeSkeleton_WithLShapeTShapeAndRing_ShouldPreserveTopology()
    {
        var lShape = BuildRectUnion((10, 10, 8, 40), (10, 42, 36, 8));
        RegionSkeletonCore.TryComputeSkeleton(lShape, new RegionSkeletonParameters(100, true), out var lResult, out var err)
            .Should().BeTrue(err);
        CountEightConnectedComponents(lResult.SkeletonRegion).Should().Be(1);
        lResult.EndPoints.Count.Should().BeGreaterThanOrEqualTo(2);

        var tShape = BuildRectUnion((10, 10, 40, 8), (26, 10, 8, 40));
        RegionSkeletonCore.TryComputeSkeleton(tShape, new RegionSkeletonParameters(100, true), out var tResult, out err)
            .Should().BeTrue(err);
        CountEightConnectedComponents(tResult.SkeletonRegion).Should().Be(1);
        tResult.BranchPoints.Should().NotBeEmpty();

        var ring = BuildRing(outerX: 10, outerY: 10, outerW: 40, outerH: 40, thickness: 6);
        RegionSkeletonCore.TryComputeSkeleton(ring, new RegionSkeletonParameters(100, true), out var ringResult, out err)
            .Should().BeTrue(err);
        CountEightConnectedComponents(ringResult.SkeletonRegion).Should().Be(1);
        ringResult.SkeletonLength.Should().BeLessThan(ring.Area);
    }

    [Fact]
    public void TryComputeSkeleton_With90DegreePolylineAndTJunction_ShouldUseCrossingNumberForBranchPoints()
    {
        // 1px 宽 90° L 形折线：拐角邻点具有 3 个 8-邻域前景邻居，但环形 0->1 跃迁仅 2 次，不应误报为分支点
        var thinL = BuildRegionFromPixels(
            Enumerable.Range(10, 11).Select(y => (10, y))
                .Concat(Enumerable.Range(10, 11).Select(x => (x, 20)))
                .ToHashSet());
        RegionSkeletonCore.TryComputeSkeleton(thinL, new RegionSkeletonParameters(100, true), out var thinLResult, out var err)
            .Should().BeTrue(err);
        CountEightConnectedComponents(thinLResult.SkeletonRegion).Should().Be(1);
        thinLResult.EndPoints.Should().HaveCount(2);
        thinLResult.BranchPoints.Should().BeEmpty();

        // 3px 宽 90° L 形细化后同样应无分支点误报
        var thickL = BuildRectUnion((10, 10, 3, 11), (10, 18, 11, 3));
        RegionSkeletonCore.TryComputeSkeleton(thickL, new RegionSkeletonParameters(100, true), out var thickLResult, out err)
            .Should().BeTrue(err);
        CountEightConnectedComponents(thickLResult.SkeletonRegion).Should().Be(1);
        thickLResult.EndPoints.Should().HaveCount(2);
        thickLResult.BranchPoints.Should().BeEmpty();

        // 1px 宽 T 型三叉线：仅交汇中心 (20, 10) 具有 A(p)=3，不应将其余 3 个邻接像素重复计为分支点
        var thinT = BuildRegionFromPixels(
            Enumerable.Range(10, 21).Select(x => (x, 10))
                .Concat(Enumerable.Range(10, 11).Select(y => (20, y)))
                .ToHashSet());
        RegionSkeletonCore.TryComputeSkeleton(thinT, new RegionSkeletonParameters(100, true), out var thinTResult, out err)
            .Should().BeTrue(err);
        CountEightConnectedComponents(thinTResult.SkeletonRegion).Should().Be(1);
        thinTResult.EndPoints.Should().HaveCount(3);
        thinTResult.BranchPoints.Should().ContainSingle().Which.Should().Be(new RegionSkeletonPoint(20, 10));

        // 1px 宽 X 型十字交叉：仅交汇中心 (20, 20) 具有 A(p)=4
        var thinX = BuildRegionFromPixels(
            Enumerable.Range(10, 21).Select(x => (x, 20))
                .Concat(Enumerable.Range(10, 21).Select(y => (20, y)))
                .ToHashSet());
        RegionSkeletonCore.TryComputeSkeleton(thinX, new RegionSkeletonParameters(100, true), out var thinXResult, out err)
            .Should().BeTrue(err);
        CountEightConnectedComponents(thinXResult.SkeletonRegion).Should().Be(1);
        thinXResult.EndPoints.Should().HaveCount(4);
        thinXResult.BranchPoints.Should().ContainSingle().Which.Should().Be(new RegionSkeletonPoint(20, 20));
    }

    [Fact]
    public void TryComputeSkeleton_WhenPreserveTopologyIsFalse_ShouldPruneShortTerminalSpur()
    {
        // 主水平骨架 (10..30, 10) 附带 2px 短毛刺 (20, 11) 与 (20, 12)
        var pixels = Enumerable.Range(10, 21).Select(x => (x, 10)).ToHashSet();
        pixels.Add((20, 11));
        pixels.Add((20, 12));
        var regionWithSpur = BuildRegionFromPixels(pixels);

        RegionSkeletonCore.TryComputeSkeleton(regionWithSpur, new RegionSkeletonParameters(100, true), out var preserved, out var err)
            .Should().BeTrue(err);
        preserved.SkeletonLength.Should().Be(23);
        preserved.EndPoints.Should().HaveCount(3);
        preserved.BranchPoints.Should().ContainSingle().Which.Should().Be(new RegionSkeletonPoint(20, 10));

        RegionSkeletonCore.TryComputeSkeleton(regionWithSpur, new RegionSkeletonParameters(100, false), out var pruned, out err)
            .Should().BeTrue(err);
        CountEightConnectedComponents(pruned.SkeletonRegion).Should().Be(1);
        pruned.SkeletonLength.Should().Be(21);
        pruned.EndPoints.Should().HaveCount(2);
        pruned.BranchPoints.Should().BeEmpty();
    }

    [Fact]
    public void TryComputeSkeleton_WithHugeSparseRegion_ShouldFailClosedToPreventOom()
    {
        var hugeSparse = new Region(
        [
            new RunLength(0, 0, 0),
            new RunLength(30_000, 30_000, 30_000)
        ]);

        var ok = RegionSkeletonCore.TryComputeSkeleton(
            hugeSparse,
            new RegionSkeletonParameters(100, true),
            out _,
            out var error);

        ok.Should().BeFalse();
        error.Should().Contain("budget");
    }

    [Fact]
    public void CanvasPlanAndClipping_ShouldClampOversizedCanvasAndViewport()
    {
        var largeRegion = new Region([new RunLength(0, 0, 8000), new RunLength(6000, 0, 0)]);
        var plan = RegionSkeletonCore.CreateStandaloneCanvasPlan(largeRegion);
        plan.CanvasWidth.Should().BeLessThanOrEqualTo(RegionSkeletonCore.MaxStandaloneCanvasDimension);
        plan.CanvasHeight.Should().BeLessThanOrEqualTo(RegionSkeletonCore.MaxStandaloneCanvasDimension);
        plan.Scale.Should().BeLessThan(1.0);

        var overlayPlan = RegionSkeletonCore.CreateOverlayCanvasPlan(100, 80);
        RegionSkeletonCore.TryClipRunToCanvas(new RunLength(10, -50, 200), in overlayPlan, out var clippedRun).Should().BeTrue();
        clippedRun.Y.Should().Be(10);
        clippedRun.StartX.Should().Be(0);
        clippedRun.EndX.Should().Be(99);

        RegionSkeletonCore.TryClipPointToCanvas(50_000, 10, in overlayPlan, out _).Should().BeFalse();
        RegionSkeletonCore.TryClipPointToCanvas(25, 30, in overlayPlan, out var pt).Should().BeTrue();
        pt.Should().Be(new RegionSkeletonPoint(25, 30));

        var wideOverlayPlan = RegionSkeletonCore.CreateOverlayCanvasPlan(20_000, 100);
        RegionSkeletonCore.TryClipRunToCanvas(new RunLength(20, 18_500, 25_000), in wideOverlayPlan, out var farRun).Should().BeTrue();
        farRun.Y.Should().Be(20);
        farRun.StartX.Should().Be(18_500);
        farRun.EndX.Should().Be(19_999);

        RegionSkeletonCore.TryClipPointToCanvas(18_750, 40, in wideOverlayPlan, out var farPt).Should().BeTrue();
        farPt.Should().Be(new RegionSkeletonPoint(18_750, 40));
    }

    private static Region BuildThickCross(
        int verticalX, int verticalY, int verticalW, int verticalH,
        int horizontalX, int horizontalY, int horizontalW, int horizontalH) =>
        BuildRectUnion(
            (verticalX, verticalY, verticalW, verticalH),
            (horizontalX, horizontalY, horizontalW, horizontalH));

    private static Region BuildRectUnion(params (int X, int Y, int W, int H)[] rects)
    {
        var pixels = new HashSet<(int X, int Y)>();
        foreach (var (rx, ry, rw, rh) in rects)
        {
            for (var y = ry; y < ry + rh; y++)
            {
                for (var x = rx; x < rx + rw; x++)
                {
                    pixels.Add((x, y));
                }
            }
        }

        return BuildRegionFromPixels(pixels);
    }

    private static Region BuildRing(int outerX, int outerY, int outerW, int outerH, int thickness)
    {
        var pixels = new HashSet<(int X, int Y)>();
        for (var y = outerY; y < outerY + outerH; y++)
        {
            for (var x = outerX; x < outerX + outerW; x++)
            {
                var insideHole = x >= outerX + thickness &&
                                 x < outerX + outerW - thickness &&
                                 y >= outerY + thickness &&
                                 y < outerY + outerH - thickness;
                if (!insideHole)
                {
                    pixels.Add((x, y));
                }
            }
        }

        return BuildRegionFromPixels(pixels);
    }

    private static Region BuildRegionFromPixels(HashSet<(int X, int Y)> pixels)
    {
        var runs = new List<RunLength>();
        foreach (var group in pixels.GroupBy(p => p.Y).OrderBy(g => g.Key))
        {
            var xs = group.Select(p => p.X).OrderBy(x => x).ToArray();
            var start = xs[0];
            var prev = xs[0];
            for (var i = 1; i < xs.Length; i++)
            {
                if (xs[i] == prev + 1)
                {
                    prev = xs[i];
                    continue;
                }

                runs.Add(new RunLength(group.Key, start, prev));
                start = xs[i];
                prev = xs[i];
            }

            runs.Add(new RunLength(group.Key, start, prev));
        }

        return new Region(runs);
    }

    private static int CountEightConnectedComponents(Region region)
    {
        if (region.IsEmpty)
        {
            return 0;
        }

        var remaining = new HashSet<(int X, int Y)>();
        foreach (var run in region.RunLengths)
        {
            for (var x = run.StartX; x <= run.EndX; x++)
            {
                remaining.Add((x, run.Y));
            }
        }

        (int dx, int dy)[] offsets =
        [
            (-1, -1), (0, -1), (1, -1),
            (-1, 0),           (1, 0),
            (-1, 1),  (0, 1),  (1, 1)
        ];

        var components = 0;
        var queue = new Queue<(int X, int Y)>();
        while (remaining.Count > 0)
        {
            var seed = remaining.First();
            remaining.Remove(seed);
            queue.Enqueue(seed);
            components++;

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                foreach (var (dx, dy) in offsets)
                {
                    var next = (cur.X + dx, cur.Y + dy);
                    if (remaining.Remove(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
        }

        return components;
    }

    [Fact]
    public void TryComputeSkeleton_WithIsolated2x2BlockAndOverlappingRuns_ShouldPreserveComponentAndDeduplicateOriginalArea()
    {
        var block2x2 = new Region(
        [
            new RunLength(10, 20, 21),
            new RunLength(10, 20, 21), // duplicate run
            new RunLength(11, 20, 21)
        ]);

        var ok = RegionSkeletonCore.TryComputeSkeleton(
            block2x2,
            new RegionSkeletonParameters(100, true),
            out var result,
            out var error);

        ok.Should().BeTrue(error);
        result.OriginalArea.Should().Be(4);
        result.SkeletonLength.Should().Be(1);
        CountEightConnectedComponents(result.SkeletonRegion).Should().Be(1);
        result.Converged.Should().BeTrue();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Action cancelled = () => RegionSkeletonCore.TryComputeSkeleton(
            block2x2,
            new RegionSkeletonParameters(100, true),
            out _,
            out _,
            cts.Token);
        cancelled.Should().Throw<OperationCanceledException>();
    }
}
