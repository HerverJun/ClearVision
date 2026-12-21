using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class BlobDetectionCoreTests
{
    [Fact]
    public void Metadata_ShouldExposeVersion140_ContractProvider_AndGenerationDependencies()
    {
        var type = typeof(BlobDetectionOperator);
        var meta = type.GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.4.0");

        var contractAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(BlobDetectionImageContractProvider));

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToHashSet();

        deps.Should().Contain(new[]
        {
            typeof(BlobAnalysisEngine),
            typeof(BlobSegmentation),
            typeof(BlobDetectionCore),
            typeof(BlobDetectionImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(OperatorImageDepthHelper)
        });

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>().ToList();
        rules.Should().HaveCount(11);
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclareDualPort56ExactVariants_WithoutMinMaxOrUnknown()
    {
        var provider = new BlobDetectionImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.BlobAnalysis,
            Array.Empty<string>(),
            OperatorLifecycle.Stable);

        contracts.Should().HaveCount(2);
        contracts.Select(c => c.InputPort).Should().BeEquivalentTo(["Image", "SourceImage"]);

        var totalVariants = contracts.Sum(c => c.Variants.Count);
        totalVariants.Should().Be(56);

        foreach (var contract in contracts)
        {
            contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
            contract.Variants.Should().HaveCount(28);
            contract.Variants.Should().NotContain(v =>
                v.Admission == ImageContractAdmission.Unknown ||
                v.Verification == ImageContractVerification.Unknown);
            contract.Variants.Should().OnlyContain(v => !v.ConversionPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase));

            var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
            allowed.Should().HaveCount(15);

            foreach (var depth in new[] { "CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F" })
            {
                allowed.Where(v => v.Depth == depth).Select(v => v.Channels).Should().BeEquivalentTo([1, 3, 4]);
                contract.Variants.Should().ContainSingle(v =>
                    v.Depth == depth &&
                    v.Channels == 2 &&
                    v.Admission == ImageContractAdmission.Rejected &&
                    v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");
            }

            foreach (var floatDepth in new[] { "CV_32F", "CV_64F" })
            {
                allowed.Where(v => v.Depth == floatDepth).Should().OnlyContain(v =>
                    v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                    v.FailureCode == "IMAGE_NONFINITE_INPUT");
            }

            foreach (var rejectedDepth in new[] { "CV_8S", "CV_32S" })
            {
                contract.Variants.Where(v => v.Depth == rejectedDepth).Should().HaveCount(4)
                    .And.OnlyContain(v =>
                        v.Admission == ImageContractAdmission.Rejected &&
                        v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
            }
        }
    }

    [Fact]
    public void TryResolveParameters_Default_ShouldSucceed()
    {
        var op = new Operator("blob-default", OperatorType.BlobAnalysis, 0, 0);
        BlobDetectionCore.TryResolveParameters(op, out var parameters, out var error).Should().BeTrue(error);
        parameters.MinArea.Should().Be(100.0);
        parameters.MaxArea.Should().Be(100000.0);
        parameters.Color.Should().Be("White");
        parameters.DetectDarkObjects.Should().BeFalse();
        parameters.SegmentationMode.Should().Be("Otsu");
        parameters.HueLow.Should().Be(0);
        parameters.HueHigh.Should().Be(180);
    }

    [Theory]
    [InlineData("MinArea", true)]
    [InlineData("MinArea", "1,000")]
    [InlineData("MaxArea", "10,000")]
    [InlineData("MinArea", "NaN")]
    [InlineData("MaxArea", "Infinity")]
    [InlineData("BgKernelSize", true)]
    [InlineData("BgKernelSize", "1,000")]
    [InlineData("BgKernelSize", 15.5)]
    [InlineData("DynamicOffset", "1,0")]
    [InlineData("DynamicOffset", "NaN")]
    [InlineData("WatershedDistRatio", "-Infinity")]
    [InlineData("MinCircularity", 1.1)]
    [InlineData("MinConvexity", -0.01)]
    [InlineData("MinInertiaRatio", "NaN")]
    [InlineData("MinRectangularity", true)]
    [InlineData("MinOrientedRectangularity", 1.5)]
    [InlineData("MinEccentricity", -0.1)]
    [InlineData("EnableColorFilter", "not-a-bool")]
    [InlineData("EnableWatershedSplit", 1)]
    [InlineData("HueLow", -1)]
    [InlineData("HueHigh", 181)]
    [InlineData("SatLow", 256)]
    [InlineData("ValHigh", "1,00")]
    public void TryResolveParameters_ShouldRejectStrictInvalidValues(string paramName, object value)
    {
        var op = new Operator("blob-invalid", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, value, "object"));

        BlobDetectionCore.TryResolveParameters(op, out _, out var error).Should().BeFalse($"'{paramName}'={value} should be rejected");
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryParseStrictDouble_ShouldRejectRawNonFiniteAndBoolAndThousands()
    {
        BlobDetectionCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
        BlobDetectionCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
        BlobDetectionCore.TryParseStrictDouble(double.NegativeInfinity, out _).Should().BeFalse();
        BlobDetectionCore.TryParseStrictDouble(float.NaN, out _).Should().BeFalse();
        BlobDetectionCore.TryParseStrictDouble(true, out _).Should().BeFalse();
        BlobDetectionCore.TryParseStrictDouble("1,000", out _).Should().BeFalse();
        BlobDetectionCore.TryParseStrictDouble("123.45", out var ok).Should().BeTrue();
        ok.Should().BeApproximately(123.45, 1e-9);
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(101, 100)]
    [InlineData(-1, 100)]
    public void TryResolveParameters_ShouldRejectInvalidAreaRange(double minArea, double maxArea)
    {
        var op = new Operator("blob-area", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", minArea, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", maxArea, "double"));

        BlobDetectionCore.TryResolveParameters(op, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_ShouldAllowHueWrapAround_AndRejectInvertedSatOrVal()
    {
        var wrapOp = new Operator("hue-wrap", OperatorType.BlobAnalysis, 0, 0);
        wrapOp.AddParameter(TestHelpers.CreateParameter("EnableColorFilter", true, "bool"));
        wrapOp.AddParameter(TestHelpers.CreateParameter("HueLow", 170, "int"));
        wrapOp.AddParameter(TestHelpers.CreateParameter("HueHigh", 10, "int"));
        BlobDetectionCore.TryResolveParameters(wrapOp, out var wrapParams, out var wrapError).Should().BeTrue(wrapError);
        wrapParams.HueLow.Should().Be(170);
        wrapParams.HueHigh.Should().Be(10);

        var badSatOp = new Operator("bad-sat", OperatorType.BlobAnalysis, 0, 0);
        badSatOp.AddParameter(TestHelpers.CreateParameter("SatLow", 200, "int"));
        badSatOp.AddParameter(TestHelpers.CreateParameter("SatHigh", 100, "int"));
        BlobDetectionCore.TryResolveParameters(badSatOp, out _, out _).Should().BeFalse();

        var badValOp = new Operator("bad-val", OperatorType.BlobAnalysis, 0, 0);
        badValOp.AddParameter(TestHelpers.CreateParameter("ValLow", 220, "int"));
        badValOp.AddParameter(TestHelpers.CreateParameter("ValHigh", 50, "int"));
        BlobDetectionCore.TryResolveParameters(badValOp, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void FeatureFilter_ShouldCompileAndEvaluate_AndFailClosedOnInvalidExpressions()
    {
        BlobDetectionCore.TryCompileFeatureFilter(
            "Area >= 100 && (Circularity >= 0.8 || AspectRatio > 2.0) && !false",
            out var compiled,
            out var err).Should().BeTrue(err);

        var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["Area"] = 150,
            ["Circularity"] = 0.85,
            ["AspectRatio"] = 1.1
        };
        compiled!.TryEvaluate(values, out var passed, out var evalErr).Should().BeTrue(evalErr);
        passed.Should().BeTrue();

        values["Circularity"] = 0.5;
        compiled.TryEvaluate(values, out passed, out evalErr).Should().BeTrue(evalErr);
        passed.Should().BeFalse();

        BlobDetectionCore.TryCompileFeatureFilter("Area >", out _, out var synErr).Should().BeFalse();
        synErr.Should().Contain("表达式意外结束");

        BlobDetectionCore.TryCompileFeatureFilter("BadField >= 1", out _, out var fieldErr).Should().BeFalse();
        fieldErr.Should().Contain("未知 FeatureFilter 字段");
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlace_DetectConflicts_AndPreserveExtensionKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["image"] = "img-placeholder",
            ["sourceimage"] = "src-placeholder",
            ["MinArea"] = 25,
            ["SegmentationMode"] = "DirectBinary",
            ["__spatial_context__"] = new { Source = "test" }
        };

        BlobDetectionCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue(error);
        inputs.Should().ContainKey("Image");
        inputs.Should().ContainKey("SourceImage");
        inputs.Should().NotContainKey("image");
        inputs.Should().NotContainKey("sourceimage");
        inputs.Should().ContainKey("MinArea");
        inputs.Should().ContainKey("SegmentationMode");
        inputs.Should().ContainKey("__spatial_context__");

        var conflict = new Dictionary<string, object>
        {
            ["Image"] = "a",
            ["image"] = "b"
        };
        BlobDetectionCore.TryNormalizeInputPorts(conflict, out var conflictErr).Should().BeFalse();
        conflictErr.Should().Contain("大小写冲突");

        var sourceConflict = new Dictionary<string, object>
        {
            ["SourceImage"] = "a",
            ["sourceimage"] = "b"
        };
        BlobDetectionCore.TryNormalizeInputPorts(sourceConflict, out conflictErr).Should().BeFalse();
        conflictErr.Should().Contain("大小写冲突");
    }

    [Fact]
    public void BisectLineSegment_AndCanvasBounds_ShouldRespectMaxSpanAndDimensionLimit()
    {
        var shortSegs = BlobDetectionCore.BisectLineSegment(10, 20, 100, 50);
        shortSegs.Should().ContainSingle().Which.Should().Be(new BlobDetectionLineSegment(10, 20, 100, 50));

        var longSegs = BlobDetectionCore.BisectLineSegment(0, 0, 20000, 0, 8192);
        longSegs.Count.Should().BeGreaterThan(1);
        longSegs.First().X1.Should().Be(0);
        longSegs.Last().X2.Should().Be(20000);
        for (var i = 0; i < longSegs.Count; i++)
        {
            Math.Abs((long)longSegs[i].X2 - longSegs[i].X1).Should().BeLessThanOrEqualTo(8192);
            if (i > 0)
            {
                longSegs[i].X1.Should().Be(longSegs[i - 1].X2);
                longSegs[i].Y1.Should().Be(longSegs[i - 1].Y2);
            }
        }

        BlobDetectionCore.IsCanvasDimensionSupported(32768, 32768).Should().BeTrue();
        BlobDetectionCore.IsCanvasDimensionSupported(32769, 100).Should().BeFalse();
        BlobDetectionCore.IsCanvasDimensionSupported(0, 100).Should().BeFalse();
    }

    [Fact]
    public void ResolveConstantGray8Value_ShouldPreserveConstantForegroundMasksInDirectBinaryMode()
    {
        BlobDetectionCore.ResolveConstantGray8Value(65535.0, isFloatingDepth: false, isDirectBinary: true).Should().Be(255);
        BlobDetectionCore.ResolveConstantGray8Value(1000.0, isFloatingDepth: false, isDirectBinary: true).Should().Be(255);
        BlobDetectionCore.ResolveConstantGray8Value(1.0, isFloatingDepth: true, isDirectBinary: true).Should().Be(255);
        BlobDetectionCore.ResolveConstantGray8Value(255.0, isFloatingDepth: true, isDirectBinary: true).Should().Be(255);
        BlobDetectionCore.ResolveConstantGray8Value(1e308, isFloatingDepth: true, isDirectBinary: true).Should().Be(255);
        BlobDetectionCore.ResolveConstantGray8Value(0.0, isFloatingDepth: false, isDirectBinary: true).Should().Be(0);
        BlobDetectionCore.ResolveConstantGray8Value(-50.0, isFloatingDepth: false, isDirectBinary: true).Should().Be(0);
        BlobDetectionCore.ResolveConstantGray8Value(double.NaN, isFloatingDepth: true, isDirectBinary: true).Should().Be(0);
    }
}
