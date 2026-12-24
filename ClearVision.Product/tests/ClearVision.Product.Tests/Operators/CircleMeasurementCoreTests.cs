using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class CircleMeasurementCoreTests
{
    [Fact]
    public void Metadata_ShouldExposeVersion130_ImageContractProvider_AndGenerationDependencies()
    {
        var meta = typeof(CircleMeasurementOperator).GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.3.0");

        var contractProviderAttr = typeof(CircleMeasurementOperator).GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractProviderAttr.Should().NotBeNull();
        contractProviderAttr!.ProviderType.Should().Be(typeof(CircleMeasurementImageContractProvider));

        var dependencyTypes = typeof(CircleMeasurementOperator)
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();

        dependencyTypes.Should().BeEquivalentTo(new[]
        {
            typeof(CircleMeasurementCore),
            typeof(CircleMeasurementImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(CircleCaliperFitV2Kernel),
            typeof(CaliperMeasurementEngine),
            typeof(IndustrialCaliperKernel),
            typeof(GeometricFittingEngine),
            typeof(GeometricFittingMath),
            typeof(GeometricFittingCircleSolver),
            typeof(GeometryRefinementKernel),
            typeof(MeasurementStatisticsHelper),
            typeof(MeasurementEvidenceFactory),
            typeof(OperatorImageDepthHelper)
        });

        var rules = typeof(CircleMeasurementOperator)
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(23);
        rules.Select(r => r.Parameter).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclareExact28Variants_WithoutUnknownOrMinMax()
    {
        var provider = new CircleMeasurementImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.CircleMeasurement, [], OperatorLifecycle.Stable);

        contracts.Should().HaveCount(1);
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.ImplicitConversionPolicy.Should().NotContain("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(15);
        allowed.Single(v => v.Depth == "CV_8U" && v.Channels == 1).Verification.Should().Be(ImageContractVerification.VerifiedSupport);
        allowed.Where(v => !(v.Depth == "CV_8U" && v.Channels == 1))
            .Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedConversion);
        allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v => v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite
                                       && v.FailureCode == CircleMeasurementCore.FailureCodeNonFiniteInput);

        var rejected2Ch = contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected &&
                        v.Channels == 2 &&
                        v.Depth is not ("CV_8S" or "CV_32S"))
            .ToArray();
        rejected2Ch.Should().HaveCount(5);
        rejected2Ch.Should().OnlyContain(v => v.FailureCode == CircleMeasurementCore.FailureCodeChannelsUnsupported);

        var rejectedDepth = contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Rejected && v.Depth is "CV_8S" or "CV_32S")
            .ToArray();
        rejectedDepth.Should().HaveCount(8);
        rejectedDepth.Should().OnlyContain(v => v.FailureCode == CircleMeasurementCore.FailureCodeDepthUnsupported);
    }

    [Theory]
    [InlineData("HoughCircle", "Dp", true)]
    [InlineData("HoughCircle", "Dp", "1,000")]
    [InlineData("HoughCircle", "Dp", "NaN")]
    [InlineData("HoughCircle", "MinDist", "Infinity")]
    [InlineData("HoughCircle", "Param1", "-Infinity")]
    [InlineData("HoughCircle", "Param2", "1,000")]
    [InlineData("HoughCircle", "MinRadius", true)]
    [InlineData("HoughCircle", "MaxRadius", "1,000")]
    [InlineData("FitEllipse", "MinRadius", true)]
    [InlineData("FitEllipse", "MaxRadius", "1,000")]
    [InlineData("FitEllipse", "MinRadius", -1)]
    [InlineData("CaliperFitV2", "NominalRadius", "1,000")]
    [InlineData("CaliperFitV2", "CaliperCount", true)]
    [InlineData("CaliperFitV2", "GaussianSigma", "NaN")]
    [InlineData("CaliperFitV2", "MaxResidualRmse", "Infinity")]
    [InlineData("CaliperFitV2", "MinCoverageRatio", 1.5)]
    [InlineData("CaliperFitV2", "MinAngularCoverageDegrees", 361.0)]
    public void ValidateParameters_ShouldRejectBoolThousandsNonFiniteAndOutOfRangeValues(
        string method,
        string paramName,
        object badValue)
    {
        var op = new Operator("circle-core-invalid", OperatorType.CircleMeasurement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "enum"));
        op.AddParameter(TestHelpers.CreateParameter(paramName, badValue, "string"));

        CircleMeasurementCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryParseMethods_ShouldAcceptValidParametersAcrossAllThreeModes()
    {
        var houghOp = new Operator("hough-ok", OperatorType.CircleMeasurement, 0, 0);
        houghOp.AddParameter(TestHelpers.CreateParameter("Method", "HoughCircle", "enum"));
        houghOp.AddParameter(TestHelpers.CreateParameter("MinRadius", 10, "int"));
        houghOp.AddParameter(TestHelpers.CreateParameter("MaxRadius", 120, "int"));
        houghOp.AddParameter(TestHelpers.CreateParameter("Dp", "1.5", "double"));
        CircleMeasurementCore.TryParseHoughParams(houghOp, out var houghParams, out var houghErr).Should().BeTrue(houghErr);
        houghParams.Dp.Should().BeApproximately(1.5, 1e-12);

        var ellipseOp = new Operator("ellipse-ok", OperatorType.CircleMeasurement, 0, 0);
        ellipseOp.AddParameter(TestHelpers.CreateParameter("Method", "FitEllipse", "enum"));
        ellipseOp.AddParameter(TestHelpers.CreateParameter("MinRadius", 5, "int"));
        ellipseOp.AddParameter(TestHelpers.CreateParameter("MaxRadius", 80, "int"));
        CircleMeasurementCore.TryParseEllipseParams(ellipseOp, out var ellipseParams, out var ellipseErr).Should().BeTrue(ellipseErr);
        ellipseParams.MaxRadius.Should().Be(80);

        var v2Op = new Operator("v2-ok", OperatorType.CircleMeasurement, 0, 0);
        v2Op.AddParameter(TestHelpers.CreateParameter("Method", "CaliperFitV2", "enum"));
        v2Op.AddParameter(TestHelpers.CreateParameter("MinRadius", 20, "int"));
        v2Op.AddParameter(TestHelpers.CreateParameter("MaxRadius", 80, "int"));
        v2Op.AddParameter(TestHelpers.CreateParameter("NominalRadius", 50.0, "double"));
        v2Op.AddParameter(TestHelpers.CreateParameter("SearchCenterMode", "ImageCenter", "enum"));
        CircleMeasurementCore.TryParseCaliperFitV2Params(v2Op, 20000, 240, out var v2Params, out var v2Err).Should().BeTrue(v2Err);
        v2Params.SearchCenterX.Should().BeApproximately(9999.5, 1e-9);
        v2Params.SearchCenterY.Should().BeApproximately(119.5, 1e-9);
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlace_AllowExtensionKeys_AndRejectConflicts()
    {
        var inputs = new Dictionary<string, object>
        {
            ["image"] = "img-placeholder",
            ["Method"] = "CaliperFitV2",
            ["MinRadius"] = 20,
            ["__spatial_context__"] = new { OriginX = 0, OriginY = 0 }
        };

        CircleMeasurementCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue(error);
        inputs.ContainsKey("Image").Should().BeTrue();
        inputs.ContainsKey("image").Should().BeFalse();
        inputs["Image"].Should().Be("img-placeholder");
        inputs.Should().ContainKey("Method");
        inputs.Should().ContainKey("MinRadius");
        inputs.Should().ContainKey("__spatial_context__");

        var conflict = new Dictionary<string, object>
        {
            ["Image"] = "a",
            ["image"] = "b"
        };
        CircleMeasurementCore.TryNormalizeInputPorts(conflict, out var conflictError).Should().BeFalse();
        conflictError.Should().Contain("Conflicting case-insensitive keys");
    }

    [Fact]
    public void CanvasAndGeometryHelpers_ShouldSupportUpTo32768AndBisectLongSegments()
    {
        CircleMeasurementCore.ValidateCanvasDimensions(32768, 240, out _).Should().BeTrue();
        CircleMeasurementCore.ValidateCanvasDimensions(32769, 240, out _).Should().BeFalse();
        CircleMeasurementCore.ValidateCanvasDimensions(0, 240, out _).Should().BeFalse();

        var segments = CircleMeasurementCore.BisectLineSegment(0, 0, 25000, 0);
        segments.Should().NotBeEmpty();
        segments.Should().OnlyContain(s =>
            Math.Abs((long)s.X2 - s.X1) <= CircleMeasurementCore.LineBisectMaxSpan &&
            Math.Abs((long)s.Y2 - s.Y1) <= CircleMeasurementCore.LineBisectMaxSpan);

        var circleSegments = CircleMeasurementCore.SampleCircleSegments(19000, 120, 60);
        circleSegments.Should().NotBeEmpty();
        circleSegments.Should().OnlyContain(s =>
            Math.Abs((long)s.X2 - s.X1) <= CircleMeasurementCore.LineBisectMaxSpan &&
            Math.Abs((long)s.Y2 - s.Y1) <= CircleMeasurementCore.LineBisectMaxSpan);

        var ellipseSegments = CircleMeasurementCore.SampleEllipseSegments(19000, 120, 120, 100, 15);
        ellipseSegments.Should().NotBeEmpty();
    }
}
