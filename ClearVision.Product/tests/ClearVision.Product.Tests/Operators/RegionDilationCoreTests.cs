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
public class RegionDilationCoreTests
{
    [Fact]
    public void Metadata_ShouldExposeContractProviderDependenciesAndRequiredPortDescriptions()
    {
        var type = typeof(RegionDilationOperator);

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(RegionDilationImageContractProvider));

        var depAttrs = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToArray();
        var depTypes = depAttrs.Select(a => a.DependencyType).Where(t => t is not null).ToArray();
        var depPaths = depAttrs.Select(a => a.SourcePath).Where(p => !string.IsNullOrEmpty(p)).ToArray();

        depTypes.Should().Contain(typeof(RegionDilationCore));
        depTypes.Should().Contain(typeof(RegionDilationImageContractProvider));
        depTypes.Should().Contain(typeof(ImageContractVariantFactory));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        depTypes.Should().Contain(typeof(OperatorImageDepthHelper));
        depPaths.Should().Contain("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs");

        var inputPorts = type.GetCustomAttributes<InputPortAttribute>().ToArray();
        inputPorts.Should().ContainSingle(p =>
            p.Name == "Region" &&
            p.IsRequired &&
            p.Description != null &&
            p.Description.Contains("Image 或 Contour 不能直接替代", StringComparison.Ordinal));
        inputPorts.Should().ContainSingle(p =>
            p.Name == "Image" &&
            !p.IsRequired &&
            p.Description != null &&
            p.Description.Contains("仅用于参考图和结果可视化", StringComparison.Ordinal));
    }

    [Fact]
    public void ImageContractProvider_ShouldReturnExact28VariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new RegionDilationImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.RegionDilation,
            ["Image"],
            OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        var unknown = contract.Variants.Where(v => v.Verification == ImageContractVerification.Unknown).ToArray();

        allowed.Should().HaveCount(15);
        rejected.Should().HaveCount(13);
        unknown.Should().BeEmpty();

        foreach (var depth in new[] { "CV_32F", "CV_64F" })
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                var v = allowed.Single(x => x.Depth == depth && x.Channels == ch);
                v.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                v.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
            }
        }

        foreach (var depth in new[] { "CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F" })
        {
            rejected.Single(x => x.Depth == depth && x.Channels == 2)
                .FailureCode.Should().Be("IMAGE_CHANNELS_UNSUPPORTED");
        }

        foreach (var depth in new[] { "CV_8S", "CV_32S" })
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                rejected.Single(x => x.Depth == depth && x.Channels == ch)
                    .FailureCode.Should().Be("IMAGE_DEPTH_UNSUPPORTED");
            }
        }

        var serialized = JsonSerializer.Serialize(contract);
        serialized.Should().NotContain("MinMax", "contract must not reference MinMax normalization");
    }

    [Fact]
    public void TryResolveParameters_ShouldParseDefaultsAndValidValues()
    {
        var defaultOp = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        RegionDilationCore.TryResolveParameters(defaultOp, out var defaults, out var err).Should().BeTrue(err);
        defaults.Should().Be(new RegionDilationParameters(RegionDilationKernelShape.Rectangle, 3, 3, 1));

        var customOp = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        customOp.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "ellipse", "string"));
        customOp.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 7, "int"));
        customOp.Parameters.Add(TestHelpers.CreateParameter("KernelHeight", "5", "int"));
        customOp.Parameters.Add(TestHelpers.CreateParameter("Iterations", 4, "int"));

        RegionDilationCore.TryResolveParameters(customOp, out var custom, out err).Should().BeTrue(err);
        custom.Should().Be(new RegionDilationParameters(RegionDilationKernelShape.Ellipse, 7, 5, 4));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryResolveParameters_WithNullOrEmptyShape_ShouldDefaultToRectangle(string? shape)
    {
        var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("KernelShape", shape!, "string"));

        RegionDilationCore.TryResolveParameters(op, out var p, out var err).Should().BeTrue(err);
        p.KernelShape.Should().Be(RegionDilationKernelShape.Rectangle);
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectInvalidTypesRangesAndDuplicates()
    {
        // Duplicate parameter name (case-insensitive)
        var dupOp = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        dupOp.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 3, "int"));
        dupOp.Parameters.Add(TestHelpers.CreateParameter("kernelwidth", 5, "int"));
        RegionDilationCore.TryResolveParameters(dupOp, out _, out var err).Should().BeFalse();
        err.Should().Contain("Duplicate");

        // Invalid shape string
        var badShape = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        badShape.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "Diamond", "string"));
        RegionDilationCore.TryResolveParameters(badShape, out _, out _).Should().BeFalse();

        // Non-string shape
        var nonStrShape = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        nonStrShape.Parameters.Add(TestHelpers.CreateParameter("KernelShape", 123, "int"));
        RegionDilationCore.TryResolveParameters(nonStrShape, out _, out _).Should().BeFalse();

        // Out-of-range integers
        foreach (var (name, val) in new[] { ("KernelWidth", 0), ("KernelWidth", 100), ("KernelHeight", 0), ("KernelHeight", 100), ("Iterations", 0), ("Iterations", 101) })
        {
            var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
            op.Parameters.Add(TestHelpers.CreateParameter(name, val, "int"));
            RegionDilationCore.TryResolveParameters(op, out _, out _).Should().BeFalse($"{name}={val} should fail");
        }

        // Strict int rejects bool, double, decimal string, thousands separator
        foreach (var badVal in new object[] { true, 3.5, "3.0", "1,000", "abc" })
        {
            var op = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
            op.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", badVal, "int"));
            RegionDilationCore.TryResolveParameters(op, out _, out _).Should().BeFalse($"value {badVal} should fail strict int parsing");
        }
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlaceAndRejectConflicts()
    {
        var region = new Region([new RunLength(10, 5, 8)]);
        var inputs = new Dictionary<string, object>
        {
            ["region"] = region,
            ["IMAGE"] = "placeholder"
        };

        RegionDilationCore.TryNormalizeInputPorts(inputs, out var err).Should().BeTrue(err);
        inputs.Should().ContainKey("Region").And.NotContainKey("region");
        inputs.Should().ContainKey("Image").And.NotContainKey("IMAGE");

        var conflict = new Dictionary<string, object>
        {
            ["Region"] = region,
            ["region"] = region
        };
        RegionDilationCore.TryNormalizeInputPorts(conflict, out err).Should().BeFalse();
        err.Should().Contain("Ambiguous");

        var imgConflict = new Dictionary<string, object>
        {
            ["Image"] = "a",
            ["image"] = "b"
        };
        RegionDilationCore.TryNormalizeInputPorts(imgConflict, out err).Should().BeFalse();
        err.Should().Contain("Ambiguous");
    }

    [Fact]
    public void TryDilateRegion_With4x4RectangleOnSinglePoint_ShouldMatchExactOpenCvAnchor()
    {
        var single = new Region([new RunLength(20, 20, 20)]);
        var parameters = new RegionDilationParameters(RegionDilationKernelShape.Rectangle, 4, 4, 1);

        RegionDilationCore.TryDilateRegion(single, parameters, out var dilated, out var err).Should().BeTrue(err);
        dilated.Area.Should().Be(16);
        dilated.RunLengths.Should().Equal(
            new RunLength(19, 19, 22),
            new RunLength(20, 19, 22),
            new RunLength(21, 19, 22),
            new RunLength(22, 19, 22));
    }

    [Theory]
    [InlineData(RegionDilationKernelShape.Rectangle, 3, 3, 1)]
    [InlineData(RegionDilationKernelShape.Rectangle, 4, 4, 1)]
    [InlineData(RegionDilationKernelShape.Rectangle, 5, 2, 2)]
    [InlineData(RegionDilationKernelShape.Cross, 3, 3, 1)]
    [InlineData(RegionDilationKernelShape.Cross, 5, 2, 2)]
    [InlineData(RegionDilationKernelShape.Cross, 4, 5, 1)]
    [InlineData(RegionDilationKernelShape.Ellipse, 3, 3, 1)]
    [InlineData(RegionDilationKernelShape.Ellipse, 5, 5, 2)]
    [InlineData(RegionDilationKernelShape.Ellipse, 5, 2, 2)]
    [InlineData(RegionDilationKernelShape.Ellipse, 6, 4, 1)]
    public void TryDilateRegion_ShouldBeRunLevelIdenticalToNaiveHashSetExpansion(
        RegionDilationKernelShape shape,
        int width,
        int height,
        int iterations)
    {
        // Multi-fragment region including negative coordinates and close gap for bridging
        var input = new Region(
        [
            new RunLength(-3, -5, -3),
            new RunLength(-3, 0, 2),
            new RunLength(0, 10, 12),
            new RunLength(2, 11, 11),
            new RunLength(5, 10, 13)
        ]);

        var parameters = new RegionDilationParameters(shape, width, height, iterations);
        RegionDilationCore.TryDilateRegion(input, parameters, out var actual, out var err).Should().BeTrue(err);

        var expected = NaiveDilate(input, shape, width, height, iterations);
        actual.RunLengths.Should().Equal(expected.RunLengths);
        actual.Area.Should().Be(expected.Area);
    }

    [Fact]
    public void TryDilateRegion_ShouldEnforceCoordinateBoundsAndAreaOverflowGates()
    {
        var outOfBounds = new Region([new RunLength(0, 999_999_999, 1_000_000_000)]);
        var p = new RegionDilationParameters(RegionDilationKernelShape.Rectangle, 5, 5, 1);

        RegionDilationCore.TryDilateRegion(outOfBounds, p, out _, out var err).Should().BeFalse();
        err.Should().Contain("safe integer bounds");

        // Huge solid rectangle that would overflow MaxOutputArea (200_000_000) after dilation
        var hugeRuns = Enumerable.Range(0, 2001)
            .Select(y => new RunLength(y, 0, 100_000))
            .ToArray();
        var hugeRegion = new Region(hugeRuns);
        RegionDilationCore.TryDilateRegion(hugeRegion, new RegionDilationParameters(RegionDilationKernelShape.Rectangle, 3, 3, 1), out _, out err)
            .Should().BeFalse();
        err.Should().Contain("exceeds safety limit");
    }

    [Fact]
    public void PreviewCanvasPlanAndViewportClip_ShouldClampOversizedBoundsSafely()
    {
        var plan = RegionDilationCore.BuildPreviewCanvasPlan(new RegionRect(-50, -20, 20_000, 10_000));
        plan.IsClamped.Should().BeTrue();
        plan.Width.Should().Be(RegionDilationCore.MaxPreviewDimension);
        plan.Height.Should().Be(RegionDilationCore.MaxPreviewDimension);

        RegionDilationCore.TryClipRunToViewport(
            new RunLength(5, -10, 500),
            offsetX: 0,
            offsetY: 0,
            viewportWidth: 100,
            viewportHeight: 100,
            out int y,
            out int sx,
            out int ex).Should().BeTrue();
        y.Should().Be(5);
        sx.Should().Be(0);
        ex.Should().Be(99);

        RegionDilationCore.TryClipRunToViewport(
            new RunLength(-1, 0, 10),
            offsetX: 0,
            offsetY: 0,
            viewportWidth: 100,
            viewportHeight: 100,
            out _,
            out _,
            out _).Should().BeFalse();
    }

    private static Region NaiveDilate(Region region, RegionDilationKernelShape shape, int width, int height, int iterations)
    {
        var spans = RegionDilationCore.BuildKernelRowSpans(shape, width, height);
        var offsets = new List<(int dx, int dy)>();
        foreach (var s in spans)
        {
            for (int dx = s.DxMin; dx <= s.DxMax; dx++)
            {
                offsets.Add((dx, s.Dy));
            }
        }

        var current = region;
        for (int iter = 0; iter < iterations; iter++)
        {
            var points = new HashSet<(int x, int y)>();
            foreach (var run in current.RunLengths)
            {
                for (int x = run.StartX; x <= run.EndX; x++)
                {
                    foreach (var (dx, dy) in offsets)
                    {
                        points.Add((x + dx, run.Y + dy));
                    }
                }
            }

            var runs = new List<RunLength>();
            foreach (var group in points.GroupBy(pt => pt.y).OrderBy(g => g.Key))
            {
                var xs = group.Select(pt => pt.x).OrderBy(x => x).ToList();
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

            current = new Region(runs);
        }

        return current;
    }
}
