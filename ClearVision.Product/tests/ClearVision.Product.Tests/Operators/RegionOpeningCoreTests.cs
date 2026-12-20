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
public class RegionOpeningCoreTests
{
    [Fact]
    public void Metadata_ShouldExposeContractProviderDependenciesAndRequiredPortDescriptions()
    {
        var operatorType = typeof(RegionOpeningOperator);

        var contractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(RegionOpeningImageContractProvider));

        var depAttrs = operatorType.GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToArray();
        depAttrs.Select(a => a.DependencyType).Should().Contain(new[]
        {
            typeof(RegionOpeningCore),
            typeof(RegionOpeningImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(OperatorImageDepthHelper)
        });
        depAttrs.Select(a => a.SourcePath).Should().Contain("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs");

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
        var provider = new RegionOpeningImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.RegionOpening, ["Image"], OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(15);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(13);
        contract.Variants.Count(v => v.Verification == ImageContractVerification.Unknown).Should().Be(0);

        foreach (var variant in contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed))
        {
            if (variant.Depth is RegionOpeningCore.DepthCv32F or RegionOpeningCore.DepthCv64F)
            {
                variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                variant.FailureCode.Should().Be(RegionOpeningCore.FailureCodeNonFiniteInput);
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
            .And.OnlyContain(v => v.FailureCode == RegionOpeningCore.FailureCodeChannelsUnsupported);

        contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Depth is RegionOpeningCore.DepthCv8S or RegionOpeningCore.DepthCv32S && v.Channels != 2)
            .Should().HaveCount(6)
            .And.OnlyContain(v => v.FailureCode == RegionOpeningCore.FailureCodeDepthUnsupported);

        contract.InputDepthPolicy.Should().NotContain("MinMax");
        contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
        contract.OutputDepthPolicy.Should().NotContain("MinMax");
        contract.DynamicRangePolicy.Should().NotContain("MinMax");
    }

    [Fact]
    public void TryResolveParameters_ShouldParseDefaultsAndValidValues()
    {
        var defaultOp = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        RegionOpeningCore.TryResolveParameters(defaultOp, out var defaultParams, out var defaultError).Should().BeTrue();
        defaultError.Should().BeEmpty();
        defaultParams.KernelShape.Should().Be(RegionOpeningKernelShape.Rectangle);
        defaultParams.KernelWidth.Should().Be(3);
        defaultParams.KernelHeight.Should().Be(3);

        var customOp = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        customOp.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "ellipse", "enum"));
        customOp.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", "7", "int"));
        customOp.Parameters.Add(TestHelpers.CreateParameter("KernelHeight", 4, "int"));
        RegionOpeningCore.TryResolveParameters(customOp, out var customParams, out _).Should().BeTrue();
        customParams.KernelShape.Should().Be(RegionOpeningKernelShape.Ellipse);
        customParams.KernelWidth.Should().Be(7);
        customParams.KernelHeight.Should().Be(4);
        customParams.KernelShapeName.Should().Be("Ellipse");

        var nullShapeOp = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        nullShapeOp.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "", "enum"));
        RegionOpeningCore.TryResolveParameters(nullShapeOp, out var nullShapeParams, out _).Should().BeTrue();
        nullShapeParams.KernelShape.Should().Be(RegionOpeningKernelShape.Rectangle);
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
        var op = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter(paramName, invalidValue, "string"));

        RegionOpeningCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectDuplicateParametersAndJsonFloat()
    {
        var dupOp = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        dupOp.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 3, "int"));
        dupOp.Parameters.Add(TestHelpers.CreateParameter("kernelwidth", 5, "int"));
        RegionOpeningCore.TryResolveParameters(dupOp, out _, out var dupError).Should().BeFalse();
        dupError.Should().Contain("Duplicate");

        using var jsonDoc = JsonDocument.Parse("{\"w\": 3.5}");
        var jsonOp = new Operator("RegionOpening", OperatorType.RegionOpening, 0, 0);
        jsonOp.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", jsonDoc.RootElement.GetProperty("w"), "int"));
        RegionOpeningCore.TryResolveParameters(jsonOp, out _, out var jsonError).Should().BeFalse();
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

        RegionOpeningCore.TryNormalizeInputPorts(inputs, out var hasImage, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        hasImage.Should().BeTrue();
        inputs.Should().ContainKey("Region");
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("region");
        inputs.Should().NotContainKey("image");

        var conflict = new Dictionary<string, object>
        {
            ["Region"] = region,
            ["region"] = region
        };
        RegionOpeningCore.TryNormalizeInputPorts(conflict, out _, out var conflictError).Should().BeFalse();
        conflictError.Should().Contain("Ambiguous");
    }

    [Fact]
    public void TryOpenRegion_ShouldSuppressIsolatedNoiseAndBreakThinBridge()
    {
        var runs = new List<RunLength>();
        // Two 8x8 blocks connected by a 1-pixel-high bridge on row 10.
        for (int y = 6; y <= 13; y++)
        {
            runs.Add(new RunLength(y, 5, 12));
            runs.Add(new RunLength(y, 17, 24));
        }
        runs.Add(new RunLength(10, 13, 16)); // thin bridge
        // Isolated 2x2 noise dot.
        runs.Add(new RunLength(25, 3, 4));
        runs.Add(new RunLength(26, 3, 4));

        var region = new Region(runs).MergeAdjacentRuns();
        var parameters = new RegionOpeningParameters(RegionOpeningKernelShape.Rectangle, 3, 3);

        RegionOpeningCore.TryOpenRegion(region, parameters, out var opened, out var error).Should().BeTrue();
        error.Should().BeEmpty();

        // Noise and thin bridge removed; main blocks preserved.
        opened.ContainsPoint(3, 25).Should().BeFalse();
        opened.ContainsPoint(14, 10).Should().BeFalse();
        opened.ContainsPoint(8, 9).Should().BeTrue();
        opened.ContainsPoint(20, 9).Should().BeTrue();
        opened.Area.Should().Be(128);
    }

    [Fact]
    public void TryOpenRegion_WithKernelLargerThanRegion_ShouldReturnEmpty()
    {
        var region = CreateRectangle(12, 12, 5, 5);
        var parameters = new RegionOpeningParameters(RegionOpeningKernelShape.Rectangle, 11, 11);

        RegionOpeningCore.TryOpenRegion(region, parameters, out var opened, out var error).Should().BeTrue();
        error.Should().BeEmpty();
        opened.IsEmpty.Should().BeTrue();
        opened.Area.Should().Be(0);
    }

    [Theory]
    [InlineData(RegionOpeningKernelShape.Rectangle, 3, 3)]
    [InlineData(RegionOpeningKernelShape.Rectangle, 4, 4)]
    [InlineData(RegionOpeningKernelShape.Rectangle, 7, 3)]
    [InlineData(RegionOpeningKernelShape.Ellipse, 5, 5)]
    [InlineData(RegionOpeningKernelShape.Ellipse, 4, 4)]
    [InlineData(RegionOpeningKernelShape.Ellipse, 7, 3)]
    [InlineData(RegionOpeningKernelShape.Cross, 5, 5)]
    [InlineData(RegionOpeningKernelShape.Cross, 4, 4)]
    [InlineData(RegionOpeningKernelShape.Cross, 7, 3)]
    public void TryOpenRegion_ShouldSatisfyAxiomsAndMatchNaivePointOracle(
        RegionOpeningKernelShape shape,
        int width,
        int height)
    {
        var region = CreateComplexTestRegion();
        var parameters = new RegionOpeningParameters(shape, width, height);

        RegionOpeningCore.TryOpenRegion(region, parameters, out var opened, out var error).Should().BeTrue();
        error.Should().BeEmpty();

        // 1. Exact equivalence against naive point-by-point erosion + dilation oracle.
        var spans = RegionOpeningCore.BuildKernelRowSpans(shape, width, height);
        var expected = NaiveOpen(region, spans);
        opened.RunLengths.Should().Equal(expected.RunLengths);

        // 2. Anti-extensivity: every pixel in opened must belong to the original region.
        foreach (var run in opened.RunLengths)
        {
            for (int x = run.StartX; x <= run.EndX; x++)
            {
                region.ContainsPoint(x, run.Y).Should().BeTrue($"({x}, {run.Y}) must be in original region for anti-extensivity");
            }
        }

        // 3. Idempotence: Open(Open(A, B), B) == Open(A, B).
        RegionOpeningCore.TryOpenRegion(opened, parameters, out var reopened, out var reError).Should().BeTrue();
        reError.Should().BeEmpty();
        reopened.RunLengths.Should().Equal(opened.RunLengths);
    }

    [Fact]
    public void CanvasPlanAndViewportClipping_ShouldClampLargeRegionsAndClipPartialRuns()
    {
        var hugeRegion = new Region([
            new RunLength(100, 50, 55),
            new RunLength(12000, 10000, 10010)
        ]);

        var plan = RegionOpeningCore.CreatePreviewCanvasPlan(hugeRegion);
        plan.Width.Should().Be(RegionOpeningCore.MaxPreviewCanvasWidth);
        plan.Height.Should().Be(RegionOpeningCore.MaxPreviewCanvasHeight);
        plan.IsClipped.Should().BeTrue();

        // Partial run crossing both left and right edges of a 10x10 viewport.
        var crossing = new RunLength(5, -3, 15);
        RegionOpeningCore.TryClipRunToViewport(crossing, 0, 0, 10, 10, out var destY, out var startX, out var endX).Should().BeTrue();
        destY.Should().Be(5);
        startX.Should().Be(0);
        endX.Should().Be(9);

        // Completely out of bounds run.
        var outside = new RunLength(10, 0, 5);
        RegionOpeningCore.TryClipRunToViewport(outside, 0, 0, 10, 10, out _, out _, out _).Should().BeFalse();

        // Extreme negative coordinates near int.MinValue must not overflow OffsetX/OffsetY.
        var extremeNegRun = new RunLength(-2_147_483_640, -2_147_483_640, -2_147_483_630);
        var extremeNegRegion = new Region([extremeNegRun]);
        var extremePlan = RegionOpeningCore.CreatePreviewCanvasPlan(extremeNegRegion);
        extremePlan.OffsetX.Should().BeGreaterThan(int.MaxValue);
        RegionOpeningCore.TryClipRunToViewport(
            extremeNegRun,
            extremePlan.OffsetX,
            extremePlan.OffsetY,
            extremePlan.Width,
            extremePlan.Height,
            out var negDestY,
            out var negStartX,
            out var negEndX).Should().BeTrue();
        negDestY.Should().Be(RegionOpeningCore.PreviewPaddingPx);
        negStartX.Should().Be(RegionOpeningCore.PreviewPaddingPx);
        negEndX.Should().Be(RegionOpeningCore.PreviewPaddingPx + 10);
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
        for (int y = 4; y <= 20; y++)
        {
            runs.Add(new RunLength(y, 6, 22));
        }
        // Small protrusion on the right edge.
        runs.Add(new RunLength(11, 23, 25));
        // Second block connected with a narrow bridge.
        for (int y = 8; y <= 18; y++)
        {
            runs.Add(new RunLength(y, 28, 38));
        }
        runs.Add(new RunLength(13, 23, 27));
        // Isolated noise specks.
        runs.Add(new RunLength(1, 2, 2));
        runs.Add(new RunLength(2, 35, 36));
        return new Region(runs).MergeAdjacentRuns();
    }

    private static Region NaiveOpen(Region region, RegionOpeningRowSpan[] spans)
    {
        var offsets = new List<(int dx, int dy)>();
        foreach (var span in spans)
        {
            for (int dx = span.DxMin; dx <= span.DxMax; dx++)
            {
                offsets.Add((dx, span.Dy));
            }
        }

        var sourcePoints = new HashSet<(int x, int y)>();
        foreach (var run in region.RunLengths)
        {
            for (int x = run.StartX; x <= run.EndX; x++)
            {
                sourcePoints.Add((x, run.Y));
            }
        }

        var eroded = new HashSet<(int x, int y)>();
        int minY = region.BoundingBox.Top - 10;
        int maxY = region.BoundingBox.Bottom + 10;
        int minX = region.BoundingBox.Left - 10;
        int maxX = region.BoundingBox.Right + 10;

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                bool allInside = true;
                foreach (var (dx, dy) in offsets)
                {
                    if (!sourcePoints.Contains((x + dx, y + dy)))
                    {
                        allInside = false;
                        break;
                    }
                }
                if (allInside)
                {
                    eroded.Add((x, y));
                }
            }
        }

        var dilated = new HashSet<(int x, int y)>();
        foreach (var (x, y) in eroded)
        {
            foreach (var (dx, dy) in offsets)
            {
                dilated.Add((x + dx, y + dy));
            }
        }

        if (dilated.Count == 0)
        {
            return new Region();
        }

        var runs = new List<RunLength>();
        foreach (var group in dilated.GroupBy(p => p.y).OrderBy(g => g.Key))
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
