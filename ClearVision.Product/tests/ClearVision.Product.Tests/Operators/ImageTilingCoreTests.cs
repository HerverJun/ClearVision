using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "Batch8_Wave3")]
public class ImageTilingCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareContractProviderAndGenerationDependencies()
    {
        var type = typeof(ImageTilingOperator);

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        Assert.NotNull(providerAttr);
        Assert.Equal(typeof(ImageTilingImageContractProvider), providerAttr!.ProviderType);

        var depTypes = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToArray();
        Assert.Contains(typeof(ImageTilingCore), depTypes);
        Assert.Contains(typeof(ImageTilingImageContractProvider), depTypes);
        Assert.Contains(typeof(ImageContractVariantFactory), depTypes);
        Assert.Contains(typeof(ImageInputRuntimeContractEvaluator), depTypes);
        Assert.Contains(typeof(OperatorImageDepthHelper), depTypes);
    }

    [Fact]
    public void ContractProvider_ShouldDeclare28ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new ImageTilingImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.ImageTiling,
            new[] { ImageTilingCore.ImageInputPort },
            OperatorLifecycle.Stable);

        Assert.Single(contracts);
        var contract = contracts[0];
        Assert.Equal(ImageTilingCore.ImageInputPort, contract.InputPort);
        Assert.DoesNotContain("MinMax", contract.ImplicitConversionPolicy, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(28, contract.Variants.Count);
        Assert.DoesNotContain(contract.Variants, v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        Assert.Equal(15, allowed.Length);
        Assert.Equal(13, rejected.Length);

        foreach (var variant in allowed)
        {
            Assert.DoesNotContain("MinMax", variant.ConversionPolicy, StringComparison.OrdinalIgnoreCase);

            if (variant.Depth is ImageTilingCore.DepthCv32F or ImageTilingCore.DepthCv64F)
            {
                Assert.Equal(ImageContractInputValuePolicy.RejectNonFinite, variant.InputValuePolicy);
                Assert.Equal("IMAGE_NONFINITE_INPUT", variant.FailureCode);
            }
            else
            {
                Assert.Equal(ImageContractInputValuePolicy.Any, variant.InputValuePolicy);
            }
        }

        Assert.All(
            rejected.Where(v => v.Channels == 2 && v.Depth is not (ImageTilingCore.DepthCv8S or ImageTilingCore.DepthCv32S)),
            v => Assert.Equal("IMAGE_CHANNELS_UNSUPPORTED", v.FailureCode));
        Assert.All(
            rejected.Where(v => v.Depth is ImageTilingCore.DepthCv8S or ImageTilingCore.DepthCv32S),
            v => Assert.Equal("IMAGE_DEPTH_UNSUPPORTED", v.FailureCode));
    }

    [Fact]
    public void TryResolveParameters_WithDefaultsAndValidOutputModes_ShouldSucceed()
    {
        var defaultOp = CreateOperator();
        Assert.True(ImageTilingCore.TryResolveParameters(defaultOp, out var defaultParams, out var err), err);
        Assert.Equal(2, defaultParams.Rows);
        Assert.Equal(2, defaultParams.Cols);
        Assert.Equal(0, defaultParams.Overlap);
        Assert.Equal(ImageTilingOutputMode.Array, defaultParams.OutputMode);

        var seqOp = CreateOperator(new Dictionary<string, object>
        {
            { "Rows", "3" },
            { "Cols", 4L },
            { "Overlap", (short)12 },
            { "OutputMode", " sequential " }
        });
        Assert.True(ImageTilingCore.TryResolveParameters(seqOp, out var seqParams, out err), err);
        Assert.Equal(3, seqParams.Rows);
        Assert.Equal(4, seqParams.Cols);
        Assert.Equal(12, seqParams.Overlap);
        Assert.Equal(ImageTilingOutputMode.Sequential, seqParams.OutputMode);

        var emptyModeOp = CreateOperator(new Dictionary<string, object> { { "OutputMode", "" } });
        Assert.True(ImageTilingCore.TryResolveParameters(emptyModeOp, out var emptyModeParams, out err), err);
        Assert.Equal(ImageTilingOutputMode.Array, emptyModeParams.OutputMode);

        var nullModeOp = new Operator("ImageTiling", OperatorType.ImageTiling, 0, 0);
        nullModeOp.AddParameter(new Parameter(Guid.NewGuid(), "OutputMode", "OutputMode", string.Empty, "enum", null!));
        Assert.True(ImageTilingCore.TryResolveParameters(nullModeOp, out var nullModeParams, out err), err);
        Assert.Equal(ImageTilingOutputMode.Array, nullModeParams.OutputMode);
    }

    [Fact]
    public void TryResolveParameters_ShouldRejectDuplicatesOutOfRangeAndInvalidTypes()
    {
        var dupOp = new Operator("ImageTiling", OperatorType.ImageTiling, 0, 0);
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "Rows", "Rows", string.Empty, "int", 2));
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "rows", "rows", string.Empty, "int", 3));
        Assert.False(ImageTilingCore.TryResolveParameters(dupOp, out _, out var dupError));
        Assert.Contains("Duplicate", dupError, StringComparison.OrdinalIgnoreCase);

        object[] invalidRows =
        [
            0,
            -1,
            ImageTilingCore.MaxRows + 1,
            true,
            2.5,
            "2.5",
            "1,000",
            "NaN",
            "Infinity",
            JsonDocument.Parse("2.5").RootElement
        ];

        foreach (var bad in invalidRows)
        {
            var op = CreateOperator(new Dictionary<string, object> { { "Rows", bad } });
            Assert.False(ImageTilingCore.TryResolveParameters(op, out _, out _));
        }

        object[] invalidOverlaps =
        [
            -1,
            ImageTilingCore.MaxOverlap + 1,
            false,
            1.2,
            "1,000",
            "Infinity"
        ];

        foreach (var bad in invalidOverlaps)
        {
            var op = CreateOperator(new Dictionary<string, object> { { "Overlap", bad } });
            Assert.False(ImageTilingCore.TryResolveParameters(op, out _, out _));
        }

        object[] invalidModes =
        [
            "Stream",
            "Batch",
            123,
            true,
            JsonDocument.Parse("42").RootElement
        ];

        foreach (var bad in invalidModes)
        {
            var op = CreateOperator(new Dictionary<string, object> { { "OutputMode", bad } });
            Assert.False(ImageTilingCore.TryResolveParameters(op, out _, out _));
        }
    }

    [Fact]
    public void TryNormalizeInputImagePort_ShouldNormalizeCaseAndRejectConflicts()
    {
        var inputs = new Dictionary<string, object> { { "image", "placeholder" } };
        Assert.True(ImageTilingCore.TryNormalizeInputImagePort(inputs, out var error), error);
        Assert.True(inputs.ContainsKey("Image"));
        Assert.False(inputs.ContainsKey("image"));

        var conflict = new Dictionary<string, object>
        {
            { "Image", "a" },
            { "image", "b" }
        };
        Assert.False(ImageTilingCore.TryNormalizeInputImagePort(conflict, out var conflictError));
        Assert.Contains("Ambiguous", conflictError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryBuildTilingPlan_NonDivisibleWithOverlap_ShouldAbsorbRemainderAndClampEdges()
    {
        var parameters = new ImageTilingParameters(Rows: 3, Cols: 4, Overlap: 5, OutputMode: ImageTilingOutputMode.Array);
        Assert.True(ImageTilingCore.TryBuildTilingPlan(103, 77, parameters, out var plan, out var error), error);

        Assert.Equal(25, plan.TileWidth);
        Assert.Equal(25, plan.TileHeight);
        Assert.Equal(12, plan.Cells.Count);

        // Top-left corner (0, 0): Base = (0,0,25,25), symmetric clamp -> Expanded = (0,0,30,30)
        var topLeft = plan.Cells[0];
        Assert.Equal(new ImageTilingRect(0, 0, 25, 25), topLeft.BaseRect);
        Assert.Equal(new ImageTilingRect(0, 0, 30, 30), topLeft.ExpandedRect);

        // Interior cell (1, 1): Base = (25,25,25,25), Expanded = (20,20,35,35)
        var interior = plan.Cells[5];
        Assert.Equal(1, interior.Row);
        Assert.Equal(1, interior.Col);
        Assert.Equal(new ImageTilingRect(25, 25, 25, 25), interior.BaseRect);
        Assert.Equal(new ImageTilingRect(20, 20, 35, 35), interior.ExpandedRect);

        // Bottom-right corner (2, 3): absorbs remainder -> Base = (75,50,28,27), Expanded = (70,45,33,32)
        var bottomRight = plan.Cells[11];
        Assert.Equal(2, bottomRight.Row);
        Assert.Equal(3, bottomRight.Col);
        Assert.Equal(new ImageTilingRect(75, 50, 28, 27), bottomRight.BaseRect);
        Assert.Equal(new ImageTilingRect(70, 45, 33, 32), bottomRight.ExpandedRect);

        Assert.Equal(plan.Cells.Sum(c => (long)c.ExpandedRect.Width * c.ExpandedRect.Height), plan.TotalTilePixels);
        Assert.All(plan.Cells, c => Assert.Equal(4, c.GridSegments.Count));
    }

    [Fact]
    public void TryBuildTilingPlan_WhenGridExceedsImageDimensions_ShouldFailClosed()
    {
        var parameters = new ImageTilingParameters(Rows: 5, Cols: 5, Overlap: 0, OutputMode: ImageTilingOutputMode.Array);
        Assert.False(ImageTilingCore.TryBuildTilingPlan(3, 3, parameters, out _, out var err));
        Assert.Contains("Cols", err, StringComparison.OrdinalIgnoreCase);

        var rowsTooBig = new ImageTilingParameters(Rows: 4, Cols: 2, Overlap: 0, OutputMode: ImageTilingOutputMode.Array);
        Assert.False(ImageTilingCore.TryBuildTilingPlan(10, 3, rowsTooBig, out _, out var rowErr));
        Assert.Contains("Rows", rowErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryParseOutputMode_WithPipeLabel_ShouldParseValidAndRejectMalformed()
    {
        Assert.True(ImageTilingCore.TryParseOutputMode("Sequential|逐块顺序输出", out var mode));
        Assert.Equal(ImageTilingOutputMode.Sequential, mode);
        Assert.False(ImageTilingCore.TryParseOutputMode("Array|", out _));
    }

    [Fact]
    public void TryBuildTilingPlan_WhenAggregatedPixelsExceedBudget_ShouldFailClosed()
    {
        var extreme = new ImageTilingParameters(Rows: 100, Cols: 100, Overlap: 10_000, OutputMode: ImageTilingOutputMode.Array);
        Assert.False(ImageTilingCore.TryBuildTilingPlan(2000, 2000, extreme, out _, out var err));
        Assert.Contains("200000000", err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryClipSegmentLiangBarsky_ShouldClipToViewportAndRejectOutside()
    {
        Assert.True(ImageTilingCore.TryClipSegmentLiangBarsky(-20000, 50, 20000, 50, 0, 0, 16384, 16384, out var clipped));
        Assert.Equal(new ImageTilingSegment(0, 50, 16384, 50), clipped);

        Assert.False(ImageTilingCore.TryClipSegmentLiangBarsky(-50, -50, -10, -10, 0, 0, 100, 100, out _));
        Assert.False(ImageTilingCore.TryClipSegmentLiangBarsky(double.NaN, 0, 10, 10, 0, 0, 100, 100, out _));
    }

    [Fact]
    public void TryBuildTilingPlan_WithCanvasWiderThan16384_ShouldPreserveFullWidthGridBorders()
    {
        var parameters = new ImageTilingParameters(Rows: 2, Cols: 2, Overlap: 0, OutputMode: ImageTilingOutputMode.Array);
        Assert.True(ImageTilingCore.TryBuildTilingPlan(20_000, 100, parameters, out var plan, out var error), error);

        Assert.Equal(4, plan.Cells.Count);
        var topRight = plan.Cells[1];
        Assert.Equal(new ImageTilingRect(10_000, 0, 10_000, 50), topRight.BaseRect);
        Assert.Equal(4, topRight.GridSegments.Count);
        Assert.Contains(topRight.GridSegments, s => s.X1 == 10_000 && s.Y1 == 0 && s.X2 == 19_999 && s.Y2 == 0);
        Assert.Contains(topRight.GridSegments, s => s.X1 == 19_999 && s.Y1 == 0 && s.X2 == 19_999 && s.Y2 == 49);

        var bottomRight = plan.Cells[3];
        Assert.Equal(new ImageTilingRect(10_000, 50, 10_000, 50), bottomRight.BaseRect);
        Assert.Contains(bottomRight.GridSegments, s => s.X1 == 19_999 && s.Y1 == 99 && s.X2 == 10_000 && s.Y2 == 99);
        Assert.Contains(bottomRight.GridSegments, s => s.X1 == 19_999 && s.Y1 == 50 && s.X2 == 19_999 && s.Y2 == 99);
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("ImageTiling", OperatorType.ImageTiling, 0, 0);
        if (parameters != null)
        {
            foreach (var (k, v) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), k, k, string.Empty, "string", v));
            }
        }

        return op;
    }
}
