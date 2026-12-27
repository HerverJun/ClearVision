using System.Reflection;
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

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class RegionErosionCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderDependenciesAndPreservePortDescriptions()
    {
        var type = typeof(RegionErosionOperator);

        var contractAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(RegionErosionImageContractProvider));

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToArray();
        var depTypes = deps.Where(d => d.DependencyType is not null).Select(d => d.DependencyType!).ToArray();
        var depPaths = deps.Where(d => !string.IsNullOrEmpty(d.SourcePath)).Select(d => d.SourcePath!).ToArray();

        depTypes.Should().Contain(typeof(RegionErosionCore));
        depTypes.Should().Contain(typeof(RegionErosionImageContractProvider));
        depTypes.Should().Contain(typeof(ImageContractVariantFactory));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        depTypes.Should().Contain(typeof(OperatorImageDepthHelper));
        depPaths.Should().Contain("ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs");

        var inputPorts = type.GetCustomAttributes<InputPortAttribute>().ToArray();
        inputPorts.Should().ContainSingle(p =>
            p.Name == "Region" &&
            p.IsRequired &&
            p.Description!.Contains("Image 或 Contour 不能直接替代", StringComparison.Ordinal));
        inputPorts.Should().ContainSingle(p =>
            p.Name == "Image" &&
            !p.IsRequired &&
            p.Description!.Contains("仅用于参考图和结果可视化", StringComparison.Ordinal));
    }

    [Fact]
    public void ImageContractProvider_ShouldExpose28ExactVariantsWithZeroUnknownAndNoMinMaxSubstring()
    {
        var provider = new RegionErosionImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.RegionErosion,
            [RegionErosionCore.ImageInputPort],
            OperatorLifecycle.Stable);

        contracts.Should().ContainSingle();
        var contract = contracts[0];
        contract.InputPort.Should().Be(RegionErosionCore.ImageInputPort);
        contract.Variants.Should().HaveCount(28);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToList();

        allowed.Should().HaveCount(15);
        rejected.Should().HaveCount(13);
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

        foreach (var v in allowed)
        {
            RegionErosionCore.AdmittedDepths.Should().Contain(v.Depth);
            RegionErosionCore.AdmittedChannels.Should().Contain(v.Channels);
            if (v.Depth is RegionErosionCore.DepthCv32F or RegionErosionCore.DepthCv64F)
            {
                v.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                v.FailureCode.Should().Be(RegionErosionCore.FailureCodeNonFiniteInput);
            }
            else
            {
                v.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.Any);
            }

            v.Condition.Should().NotContain("MinMax", "contract condition must not contain MinMax");
            v.ConversionPolicy.Should().NotContain("MinMax", "conversion policy must not contain MinMax");
            v.OutputDepthPolicy.Should().NotContain("MinMax", "output depth policy must not contain MinMax");
            v.DynamicRangePolicy.Should().NotContain("MinMax", "dynamic range policy must not contain MinMax");
        }

        foreach (var v in rejected.Where(r => r.Channels == 2))
        {
            v.FailureCode.Should().Be("IMAGE_CHANNELS_UNSUPPORTED");
        }

        foreach (var v in rejected.Where(r => r.Channels != 2))
        {
            RegionErosionCore.RejectedDepths.Should().Contain(v.Depth);
            v.FailureCode.Should().Be("IMAGE_DEPTH_UNSUPPORTED");
        }

        contract.InputDepthPolicy.Should().NotContain("MinMax");
        contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
        contract.OutputDepthPolicy.Should().NotContain("MinMax");
        contract.DynamicRangePolicy.Should().NotContain("MinMax");
    }

    [Fact]
    public void TryResolveParameters_ShouldUseDefaultsWhenUnset()
    {
        var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);

        RegionErosionCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.KernelShape.Should().Be(RegionErosionKernelShape.Rectangle);
        p.KernelShapeName.Should().Be("Rectangle");
        p.KernelWidth.Should().Be(3);
        p.KernelHeight.Should().Be(3);
        p.Iterations.Should().Be(1);
    }

    [Theory]
    [InlineData("rectangle", RegionErosionKernelShape.Rectangle, "Rectangle")]
    [InlineData("ELLIPSE", RegionErosionKernelShape.Ellipse, "Ellipse")]
    [InlineData(" Cross ", RegionErosionKernelShape.Cross, "Cross")]
    [InlineData("", RegionErosionKernelShape.Rectangle, "Rectangle")]
    [InlineData("   ", RegionErosionKernelShape.Rectangle, "Rectangle")]
    [InlineData(null, RegionErosionKernelShape.Rectangle, "Rectangle")]
    public void TryResolveParameters_ShouldParseValidKernelShapes(
        string? rawShape,
        RegionErosionKernelShape expectedShape,
        string expectedName)
    {
        var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("KernelShape", rawShape!, "string"));

        RegionErosionCore.TryResolveParameters(op, out var p, out var error).Should().BeTrue(error);
        p.KernelShape.Should().Be(expectedShape);
        p.KernelShapeName.Should().Be(expectedName);
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectInvalidShapesNonStringsDuplicatesAndBadIntegers()
    {
        var badShape = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
        badShape.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "Diamond", "string"));
        RegionErosionCore.TryResolveParameters(badShape, out _, out _).Should().BeFalse();

        var nonStringShape = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
        nonStringShape.Parameters.Add(TestHelpers.CreateParameter("KernelShape", 1, "int"));
        RegionErosionCore.TryResolveParameters(nonStringShape, out _, out _).Should().BeFalse();

        var duplicate = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
        duplicate.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 3, "int"));
        duplicate.Parameters.Add(TestHelpers.CreateParameter("kernelwidth", 5, "int"));
        RegionErosionCore.TryResolveParameters(duplicate, out _, out _).Should().BeFalse();

        foreach (var badInt in new object[] { 0, 100, true, 3.5, "3.0", "1,000", "abc" })
        {
            var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
            op.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", badInt, "int"));
            RegionErosionCore.TryResolveParameters(op, out _, out _).Should().BeFalse($"value '{badInt}' should be rejected");
        }

        foreach (var badIter in new object[] { 0, 101, false, 2.5, "1,0" })
        {
            var op = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
            op.Parameters.Add(TestHelpers.CreateParameter("Iterations", badIter, "int"));
            RegionErosionCore.TryResolveParameters(op, out _, out _).Should().BeFalse($"iteration '{badIter}' should be rejected");
        }

        using var doc = JsonDocument.Parse("3.0");
        var jsonFloat = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
        jsonFloat.Parameters.Add(TestHelpers.CreateParameter("KernelHeight", doc.RootElement.Clone(), "int"));
        RegionErosionCore.TryResolveParameters(jsonFloat, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeCaseInplaceAndRejectDuplicates()
    {
        var inputs = new Dictionary<string, object>
        {
            ["region"] = new Region(),
            ["image"] = null!
        };

        RegionErosionCore.TryNormalizeInputPorts(inputs, out var hasRegion, out var hasNonNullImage, out var error)
            .Should().BeTrue(error);
        hasRegion.Should().BeTrue();
        hasNonNullImage.Should().BeFalse();
        inputs.Should().ContainKey("Region").And.NotContainKey("region");
        inputs.Should().ContainKey("Image").And.NotContainKey("image");

        var duplicateInputs = new Dictionary<string, object>
        {
            ["Region"] = new Region(),
            ["region"] = new Region()
        };
        RegionErosionCore.TryNormalizeInputPorts(duplicateInputs, out _, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(RegionErosionKernelShape.Rectangle, 3, 3, 1)]
    [InlineData(RegionErosionKernelShape.Rectangle, 5, 7, 1)]
    [InlineData(RegionErosionKernelShape.Rectangle, 4, 4, 1)]
    [InlineData(RegionErosionKernelShape.Rectangle, 6, 2, 2)]
    [InlineData(RegionErosionKernelShape.Ellipse, 3, 3, 1)]
    [InlineData(RegionErosionKernelShape.Ellipse, 5, 7, 2)]
    [InlineData(RegionErosionKernelShape.Ellipse, 4, 4, 1)]
    [InlineData(RegionErosionKernelShape.Ellipse, 6, 2, 1)]
    [InlineData(RegionErosionKernelShape.Cross, 3, 3, 1)]
    [InlineData(RegionErosionKernelShape.Cross, 5, 7, 2)]
    [InlineData(RegionErosionKernelShape.Cross, 4, 4, 1)]
    [InlineData(RegionErosionKernelShape.Cross, 6, 2, 1)]
    public void TryErodeRegion_ShouldMatchNaivePixelByPixelOracleExactly(
        RegionErosionKernelShape shape,
        int kernelWidth,
        int kernelHeight,
        int iterations)
    {
        var complexRegion = BuildComplexRegionWithHoleFragmentsAndUnmergedRuns();
        var parameters = new RegionErosionParameters(shape, shape.ToString(), kernelWidth, kernelHeight, iterations);

        RegionErosionCore.TryErodeRegion(complexRegion, parameters, out var actual, out var error)
            .Should().BeTrue(error);

        var expected = NaiveErode(complexRegion, shape, kernelWidth, kernelHeight, iterations);

        actual.RunLengths.Should().Equal(expected.RunLengths);
        actual.Area.Should().Be(expected.Area);
    }

    [Fact]
    public void TryErodeRegion_ShouldHandleNegativeCoordinatesAndEarlyExitWhenErodedToEmpty()
    {
        var negRuns = new List<RunLength>();
        for (int y = -20; y <= -10; y++)
        {
            negRuns.Add(new RunLength(y, -30, -20));
        }
        var region = new Region(negRuns);
        var parameters = new RegionErosionParameters(RegionErosionKernelShape.Rectangle, "Rectangle", 3, 3, 1);

        RegionErosionCore.TryErodeRegion(region, parameters, out var eroded, out var error).Should().BeTrue(error);
        var expected = NaiveErode(region, RegionErosionKernelShape.Rectangle, 3, 3, 1);
        eroded.RunLengths.Should().Equal(expected.RunLengths);
        eroded.BoundingBox.X.Should().Be(-29);
        eroded.BoundingBox.Y.Should().Be(-19);

        var hugeIterParams = new RegionErosionParameters(RegionErosionKernelShape.Rectangle, "Rectangle", 3, 3, 100);
        RegionErosionCore.TryErodeRegion(region, hugeIterParams, out var empty, out error).Should().BeTrue(error);
        empty.IsEmpty.Should().BeTrue();
        empty.Area.Should().Be(0);
    }

    [Fact]
    public void BuildCanvasPlan_ShouldClampHugeBoundingBoxAndPreventOverflow()
    {
        var hugeBbox = new RegionRect(-50_000, -50_000, 120_000, 80_000);
        var plan = RegionErosionCore.BuildCanvasPlan(hugeBbox);

        plan.IsScaled.Should().BeTrue();
        plan.Width.Should().BeInRange(RegionErosionCore.MinCanvasWidth, RegionErosionCore.MaxCanvasDimension);
        plan.Height.Should().BeInRange(RegionErosionCore.MinCanvasHeight, RegionErosionCore.MaxCanvasDimension);
        plan.Scale.Should().BeGreaterThan(0.0).And.BeLessThan(1.0);
    }

    private static Region BuildComplexRegionWithHoleFragmentsAndUnmergedRuns()
    {
        var runs = new List<RunLength>();

        // Main block 16x16 with a 3x3 internal hole, intentionally split into adjacent unmerged runs.
        for (int y = 10; y <= 25; y++)
        {
            if (y is >= 16 and <= 18)
            {
                runs.Add(new RunLength(y, 10, 12));
                runs.Add(new RunLength(y, 13, 15));
                runs.Add(new RunLength(y, 19, 25));
            }
            else
            {
                runs.Add(new RunLength(y, 10, 17));
                runs.Add(new RunLength(y, 18, 25));
            }
        }

        // Disconnected small fragment (should disappear quickly under erosion).
        runs.Add(new RunLength(30, 30, 31));
        runs.Add(new RunLength(31, 30, 31));

        // Second block partially touching diagonal coordinates.
        for (int y = 32; y <= 40; y++)
        {
            runs.Add(new RunLength(y, 40, 50));
        }

        return new Region(runs);
    }

    private static Region NaiveErode(
        Region region,
        RegionErosionKernelShape shape,
        int width,
        int height,
        int iterations)
    {
        var spans = RegionErosionCore.BuildKernelRowSpans(shape, width, height);
        var offsets = new List<(int dx, int dy)>();
        foreach (var span in spans)
        {
            for (int dx = span.DxMin; dx <= span.DxMax; dx++)
            {
                offsets.Add((dx, span.Dy));
            }
        }

        var current = region.MergeAdjacentRuns();
        int minDx = offsets.Min(o => o.dx);
        int maxDx = offsets.Max(o => o.dx);
        int minDy = offsets.Min(o => o.dy);
        int maxDy = offsets.Max(o => o.dy);

        for (int iter = 0; iter < iterations; iter++)
        {
            if (current.IsEmpty)
            {
                return new Region();
            }

            var bbox = current.BoundingBox;
            int minY = bbox.Y - maxDy;
            int maxY = bbox.Bottom - 1 - minDy;
            int minX = bbox.X - maxDx;
            int maxX = bbox.Right - 1 - minDx;

            var outRuns = new List<RunLength>();
            for (int y = minY; y <= maxY; y++)
            {
                int runStart = -1;
                bool inRun = false;

                for (int x = minX; x <= maxX; x++)
                {
                    bool allInside = true;
                    foreach (var (dx, dy) in offsets)
                    {
                        if (!current.ContainsPoint(x + dx, y + dy))
                        {
                            allInside = false;
                            break;
                        }
                    }

                    if (allInside && !inRun)
                    {
                        runStart = x;
                        inRun = true;
                    }
                    else if (!allInside && inRun)
                    {
                        outRuns.Add(new RunLength(y, runStart, x - 1));
                        inRun = false;
                    }
                }

                if (inRun)
                {
                    outRuns.Add(new RunLength(y, runStart, maxX));
                }
            }

            current = new Region(outRuns).MergeAdjacentRuns();
        }

        return current;
    }

    [Fact]
    public void TryMapRunToCanvas_WhenScaledAcrossOppositeIntExtremes_ShouldNotOverflow()
    {
        var plan = new RegionErosionCanvasPlan(
            Width: 4096,
            Height: 4096,
            OriginX: -1_500_000_000,
            OriginY: -1_500_000_000,
            PadX: 20.0,
            PadY: 20.0,
            Scale: 4056.0 / 3_000_000_000.0,
            IsScaled: true);

        var farPositiveRun = new RunLength(1_400_000_000, 1_300_000_000, 1_450_000_000);
        RegionErosionCore.TryMapRunToCanvas(
            farPositiveRun,
            plan,
            out var yStart,
            out var yEnd,
            out var xStart,
            out var xEnd).Should().BeTrue();
        yStart.Should().BeGreaterThan(2000).And.BeLessThan(4096);
        yEnd.Should().BeGreaterThanOrEqualTo(yStart).And.BeLessThan(4096);
        xStart.Should().BeGreaterThan(2000).And.BeLessThan(4096);
        xEnd.Should().BeGreaterThanOrEqualTo(xStart).And.BeLessThan(4096);
    }

    [Fact]
    public void BuildKernelRowSpans_Even2x2CrossAndEllipse_AndPipeLabelShape_ShouldMatchOpenCvCenter()
    {
        // 2x2 Cross and Ellipse must include origin (0,0) across all four region morphology cores
        RegionErosionCore.BuildKernelRowSpans(RegionErosionKernelShape.Cross, 2, 2)
            .Should().Contain(s => s.Dy == 0 && s.DxMin <= 0 && s.DxMax >= 0);
        RegionErosionCore.BuildKernelRowSpans(RegionErosionKernelShape.Ellipse, 2, 2)
            .Should().Contain(s => s.Dy == 0 && s.DxMin <= 0 && s.DxMax >= 0);

        RegionDilationCore.BuildKernelRowSpans(RegionDilationKernelShape.Cross, 2, 2)
            .Should().Contain(s => s.Dy == 0 && s.DxMin <= 0 && s.DxMax >= 0);
        RegionDilationCore.BuildKernelRowSpans(RegionDilationKernelShape.Ellipse, 2, 2)
            .Should().Contain(s => s.Dy == 0 && s.DxMin <= 0 && s.DxMax >= 0);

        RegionOpeningCore.BuildKernelRowSpans(RegionOpeningKernelShape.Cross, 2, 2)
            .Should().Contain(s => s.Dy == 0 && s.DxMin <= 0 && s.DxMax >= 0);
        RegionClosingCore.BuildKernelRowSpans(RegionClosingKernelShape.Ellipse, 2, 2)
            .Should().Contain(s => s.Dy == 0 && s.DxMin <= 0 && s.DxMax >= 0);

        // Pipe-delimited enum labels "Value|Label" must parse cleanly across all four operators
        var erosionOp = new Operator("RegionErosion", OperatorType.RegionErosion, 0, 0);
        erosionOp.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "Ellipse|椭圆形", "enum"));
        RegionErosionCore.TryResolveParameters(erosionOp, out var erP, out var erErr).Should().BeTrue(erErr);
        erP.KernelShape.Should().Be(RegionErosionKernelShape.Ellipse);

        var dilationOp = new Operator("RegionDilation", OperatorType.RegionDilation, 0, 0);
        dilationOp.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "Cross|十字形", "enum"));
        RegionDilationCore.TryResolveParameters(dilationOp, out var diP, out var diErr).Should().BeTrue(diErr);
        diP.KernelShape.Should().Be(RegionDilationKernelShape.Cross);

        RegionOpeningCore.TryParseKernelShape("Rectangle|矩形", out var opShape).Should().BeTrue();
        opShape.Should().Be(RegionOpeningKernelShape.Rectangle);
        RegionClosingCore.TryParseKernelShape("Ellipse|椭圆形", out var clShape).Should().BeTrue();
        clShape.Should().Be(RegionClosingKernelShape.Ellipse);
    }
}
