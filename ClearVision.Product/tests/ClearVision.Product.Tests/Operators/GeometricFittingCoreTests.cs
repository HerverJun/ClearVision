// GeometricFittingCoreTests.cs
// GeometricFittingCore 与 GeometricFittingImageContractProvider 纯托管单元测试

using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class GeometricFittingCoreTests
{
    [Fact]
    public void Metadata_ShouldExposeVersion130_ContractProvider_AndGenerationDependencies()
    {
        var type = typeof(GeometricFittingOperator);

        var meta = type.GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.3.0");

        var providerAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(GeometricFittingImageContractProvider));

        var depTypes = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(a => a.DependencyType)
            .ToHashSet();

        depTypes.Should().Contain(typeof(GeometricFittingCore));
        depTypes.Should().Contain(typeof(GeometricFittingImageContractProvider));
        depTypes.Should().Contain(typeof(ImageContractVariantFactory));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        depTypes.Should().Contain(typeof(OperatorImageDepthHelper));
        depTypes.Should().Contain(typeof(GeometricFittingEngine));
        depTypes.Should().Contain(typeof(GeometricFittingMath));
        depTypes.Should().Contain(typeof(GeometricFittingLineSolver));
        depTypes.Should().Contain(typeof(GeometricFittingCircleSolver));
        depTypes.Should().Contain(typeof(GeometricFittingEllipseSolver));
        depTypes.Should().Contain(typeof(DevernaySubpixelEdgeEngine));
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclareExact28Variants_WithoutMinMaxOrUnknown()
    {
        var provider = new GeometricFittingImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.GeometricFitting, [], OperatorLifecycle.Stable);

        contracts.Should().HaveCount(1);
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);
        contract.Variants.Should().NotContain(v => v.ConversionPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase));

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
        allowed.Should().HaveCount(15);

        allowed.Single(v => v.Depth == "CV_8U" && v.Channels == 1)
            .Verification.Should().Be(ImageContractVerification.VerifiedSupport);

        foreach (var variant in allowed.Where(v => v.Depth is "CV_32F" or "CV_64F"))
        {
            variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
            variant.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
        }

        foreach (var variant in allowed.Where(v => !(v.Depth == "CV_8U" && v.Channels == 1)))
        {
            variant.Verification.Should().Be(ImageContractVerification.VerifiedConversion);
        }

        var rejectedChannels = contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S"))
            .ToList();
        rejectedChannels.Should().HaveCount(5);
        rejectedChannels.Should().OnlyContain(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        var rejectedDepths = contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Depth is "CV_8S" or "CV_32S")
            .ToList();
        rejectedDepths.Should().HaveCount(8);
        rejectedDepths.Should().OnlyContain(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlace_AllowExtensionKeys_AndRejectCaseConflicts()
    {
        var inputs = new Dictionary<string, object>
        {
            ["image"] = "img-placeholder",
            ["points"] = new[] { new Position(1, 2) },
            ["FitType"] = "Line",
            ["PointSource"] = "InputPoints",
            ["__spatial_context__"] = new Dictionary<string, object> { ["roi"] = "ok" }
        };

        GeometricFittingCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue(error);
        inputs.Should().ContainKey("Image");
        inputs.Should().ContainKey("Points");
        inputs.Should().NotContainKey("image");
        inputs.Should().NotContainKey("points");
        inputs.Should().ContainKey("FitType");
        inputs.Should().ContainKey("PointSource");
        inputs.Should().ContainKey("__spatial_context__");

        var conflicting = new Dictionary<string, object>
        {
            ["Image"] = "a",
            ["image"] = "b"
        };
        GeometricFittingCore.TryNormalizeInputPorts(conflicting, out var conflictError).Should().BeFalse();
        conflictError.Should().Contain("Conflicting");

        var conflictingPoints = new Dictionary<string, object>
        {
            ["Points"] = "a",
            ["points"] = "b"
        };
        GeometricFittingCore.TryNormalizeInputPorts(conflictingPoints, out var pointsConflictError).Should().BeFalse();
        pointsConflictError.Should().Contain("Conflicting");
    }

    [Theory]
    [InlineData("Threshold", true)]
    [InlineData("Threshold", "1,000")]
    [InlineData("Threshold", "NaN")]
    [InlineData("Threshold", "Infinity")]
    [InlineData("Threshold", -1.0)]
    [InlineData("Threshold", 256.0)]
    [InlineData("MinArea", true)]
    [InlineData("MinArea", "1,000")]
    [InlineData("MinArea", -5)]
    [InlineData("MinPoints", true)]
    [InlineData("MinPoints", "1,000")]
    [InlineData("MinPoints", 2)]
    [InlineData("MinPoints", 10001)]
    [InlineData("RansacIterations", true)]
    [InlineData("RansacIterations", "1,000")]
    [InlineData("RansacIterations", 9)]
    [InlineData("RansacIterations", 5001)]
    [InlineData("RansacInlierThreshold", true)]
    [InlineData("RansacInlierThreshold", "1,000")]
    [InlineData("RansacInlierThreshold", 0.05)]
    [InlineData("RansacInlierThreshold", 100.5)]
    [InlineData("FitType", "Triangle")]
    [InlineData("PointSource", "UnknownSource")]
    [InlineData("ContourSelection", "Random")]
    [InlineData("RobustMethod", "Median")]
    public void TryParseParameters_WithInvalidValues_ShouldFailClosed(string name, object value)
    {
        var op = new Operator("GeoFitInvalid", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(name, value, "object"));

        GeometricFittingCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryParseParameters_WithInvertedSubpixelThresholds_ShouldFailClosed()
    {
        var op = new Operator("GeoFitInverted", OperatorType.GeometricFitting, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("PointSource", "SubpixelEdges", "string"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeLowThreshold", 80.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("EdgeHighThreshold", 40.0, "double"));

        GeometricFittingCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("EdgeLowThreshold");
    }

    [Fact]
    public void TryExtractInputPoints_ShouldSupportPolymorphicPoints_AndRejectInvalidValues()
    {
        var validInputs = new Dictionary<string, object>
        {
            ["Points"] = new object[]
            {
                new Position(10.5, 20.5),
                new GeoPoint2D(30.0, 40.0),
                new Dictionary<string, object> { ["X"] = "50.25", ["Y"] = 60 }
            }
        };

        GeometricFittingCore.TryExtractInputPoints(validInputs, out var pts, out var error).Should().BeTrue(error);
        pts.Should().HaveCount(3);
        pts[2].X.Should().BeApproximately(50.25, 1e-9);

        var nanInputs = new Dictionary<string, object>
        {
            ["Points"] = new[] { new Position(10, 20), new Position(double.NaN, 30) }
        };
        GeometricFittingCore.TryExtractInputPoints(nanInputs, out _, out _).Should().BeFalse();

        var commaInputs = new Dictionary<string, object>
        {
            ["Points"] = new[] { new Dictionary<string, object> { ["X"] = "1,000", ["Y"] = 2 } }
        };
        GeometricFittingCore.TryExtractInputPoints(commaInputs, out _, out _).Should().BeFalse();

        var boolInputs = new Dictionary<string, object>
        {
            ["Points"] = new[] { new Dictionary<string, object> { ["X"] = true, ["Y"] = 2 } }
        };
        GeometricFittingCore.TryExtractInputPoints(boolInputs, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void ComputeEffectiveContourUpscale_AndBisectLineSegment_ShouldStayWithinBounds()
    {
        GeometricFittingCore.ComputeEffectiveContourUpscale(320, 240).Should().Be(4);
        GeometricFittingCore.ComputeEffectiveContourUpscale(20000, 160).Should().Be(1);
        GeometricFittingCore.ComputeEffectiveContourUpscale(10000, 160).Should().Be(3);

        var segments = GeometricFittingCore.BisectLineSegment(0, 10, 20000, 10, maxSpan: 4096);
        segments.Count.Should().BeGreaterThanOrEqualTo(5);
        segments.Should().OnlyContain(s => Math.Max(Math.Abs(s.X2 - s.X1), Math.Abs(s.Y2 - s.Y1)) <= 4096.0);
        segments[0].X1.Should().Be(0);
        segments[^1].X2.Should().Be(20000);
    }

    private readonly struct FieldOnlyPoint2d(double x, double y)
    {
        public readonly double X = x;
        public readonly double Y = y;
    }

    [Fact]
    public void TryExtractInputPoints_WithFieldOnlyPointStructs_ShouldExtractAndRejectNonFiniteFields()
    {
        var okInputs = new Dictionary<string, object>
        {
            ["Points"] = new object[]
            {
                new FieldOnlyPoint2d(12.5, 34.25),
                new FieldOnlyPoint2d(56.75, 78.5)
            }
        };

        GeometricFittingCore.TryExtractInputPoints(okInputs, out var points, out var error).Should().BeTrue(error);
        points.Should().HaveCount(2);
        points[0].X.Should().Be(12.5);
        points[1].Y.Should().Be(78.5);

        var nanFieldInputs = new Dictionary<string, object>
        {
            ["Points"] = new object[] { new FieldOnlyPoint2d(double.PositiveInfinity, 1.0) }
        };
        GeometricFittingCore.TryExtractInputPoints(nanFieldInputs, out _, out _).Should().BeFalse();
    }
}
