using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class DistanceTransformCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110MaskSizeMax5AndGenerationDependencies()
    {
        var operatorType = typeof(DistanceTransformOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var contractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(DistanceTransformImageContractProvider));

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(new[]
        {
            typeof(DistanceTransformCore),
            typeof(DistanceTransformImageContractProvider),
            typeof(OperatorImageDepthHelper)
        });

        var paramAttrs = operatorType
            .GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

        paramAttrs.Should().ContainKey("MaskSize");
        paramAttrs["MaskSize"].DefaultValue.Should().Be(5);
        paramAttrs["MaskSize"].Min.Should().Be(3);
        paramAttrs["MaskSize"].Max.Should().Be(5);

        paramAttrs.Should().ContainKey("DistanceType");
        var optionKeys = paramAttrs["DistanceType"].Options!
            .Select(opt => opt.Split('|')[0])
            .ToArray();
        optionKeys.Should().Contain(new[] { "Euclidean", "Manhattan", "Chessboard", "C" });
        optionKeys.Should().NotContain(opt => opt.Equals("L12", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ImageContractProvider_ShouldCoverAll28ExactVariantsAndAvoidMinMaxPolicy()
    {
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(DistanceTransformOperator),
            OperatorType.DistanceTransform);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Should().HaveCount(28);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).Should().HaveCount(19);
    }

    [Fact]
    public void TryParseParameters_WithDefaults_ShouldMatchDeclaredDefaults()
    {
        var op = CreateOperator();

        var ok = DistanceTransformCore.TryParseParameters(op, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.Metric.Should().Be(DistanceTransformMetric.Euclidean);
        parsed.CanonicalDistanceType.Should().Be("Euclidean");
        parsed.MaskSize.Should().Be(5);
        parsed.EffectiveOpenCvMaskSize.Should().Be(5);
        parsed.Signed.Should().BeFalse();
        parsed.Threshold.Should().Be(127.0);
        parsed.Invert.Should().BeFalse();
        parsed.Normalize.Should().BeFalse();
        parsed.MaxDistanceLimit.Should().Be(0.0);
        parsed.ValidateAnalyticAccuracy.Should().BeFalse();
    }

    [Theory]
    [InlineData("Euclidean", 3, DistanceTransformMetric.Euclidean, "Euclidean", 3)]
    [InlineData("euclidean", 5, DistanceTransformMetric.Euclidean, "Euclidean", 5)]
    [InlineData("L2", 3, DistanceTransformMetric.Euclidean, "Euclidean", 3)]
    [InlineData("Manhattan", 3, DistanceTransformMetric.Manhattan, "Manhattan", 3)]
    [InlineData("Manhattan", 5, DistanceTransformMetric.Manhattan, "Manhattan", 3)]
    [InlineData("l1", 5, DistanceTransformMetric.Manhattan, "Manhattan", 3)]
    [InlineData("Chessboard", 3, DistanceTransformMetric.Chessboard, "Chessboard", 3)]
    [InlineData("Chessboard", 5, DistanceTransformMetric.Chessboard, "Chessboard", 3)]
    [InlineData("C", 3, DistanceTransformMetric.Chessboard, "C", 3)]
    [InlineData("c", 5, DistanceTransformMetric.Chessboard, "C", 3)]
    internal void TryParseParameters_ShouldResolveDistanceTypeAndEffectiveOpenCvMaskSize(
        string distanceType,
        int maskSize,
        DistanceTransformMetric expectedMetric,
        string expectedCanonical,
        int expectedEffectiveMask)
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("DistanceType", distanceType, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("MaskSize", maskSize, "int"));

        var ok = DistanceTransformCore.TryParseParameters(op, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.Metric.Should().Be(expectedMetric);
        parsed.CanonicalDistanceType.Should().Be(expectedCanonical);
        parsed.MaskSize.Should().Be(maskSize);
        parsed.EffectiveOpenCvMaskSize.Should().Be(expectedEffectiveMask);
    }

    [Fact]
    public void TryParseParameters_ShouldAcceptExactIntegralFloatsAndInvariantJsonUnderCommaCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            using var jsonFloatMaskDoc = JsonDocument.Parse("3.0");
            using var jsonThresholdDoc = JsonDocument.Parse("128.5");
            using var jsonSignedDoc = JsonDocument.Parse("true");

            var op = CreateOperator();
            op.AddParameter(TestHelpers.CreateParameter("MaskSize", jsonFloatMaskDoc.RootElement.Clone(), "int"));
            op.AddParameter(TestHelpers.CreateParameter("Threshold", jsonThresholdDoc.RootElement.Clone(), "double"));
            op.AddParameter(TestHelpers.CreateParameter("MaxDistanceLimit", "250.75", "double"));
            op.AddParameter(TestHelpers.CreateParameter("Signed", jsonSignedDoc.RootElement.Clone(), "bool"));
            op.AddParameter(TestHelpers.CreateParameter("Invert", "true", "bool"));
            op.AddParameter(TestHelpers.CreateParameter("Normalize", "false", "bool"));

            var ok = DistanceTransformCore.TryParseParameters(op, out var parsed, out var error);

            ok.Should().BeTrue(error);
            parsed.MaskSize.Should().Be(3);
            parsed.Threshold.Should().BeApproximately(128.5, 1e-9);
            parsed.MaxDistanceLimit.Should().BeApproximately(250.75, 1e-9);
            parsed.Signed.Should().BeTrue();
            parsed.Invert.Should().BeTrue();
            parsed.Normalize.Should().BeFalse();

            var opDoubleMask = CreateOperator();
            opDoubleMask.AddParameter(TestHelpers.CreateParameter("MaskSize", 5.0, "int"));
            DistanceTransformCore.TryParseParameters(opDoubleMask, out var parsed5, out var err5).Should().BeTrue(err5);
            parsed5.MaskSize.Should().Be(5);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData("MaskSize", 0)]
    [InlineData("MaskSize", 1)]
    [InlineData("MaskSize", 2)]
    [InlineData("MaskSize", 4)]
    [InlineData("MaskSize", 6)]
    [InlineData("MaskSize", 7)]
    [InlineData("MaskSize", -3)]
    [InlineData("MaskSize", 3.5)]
    [InlineData("MaskSize", "3.5")]
    [InlineData("MaskSize", "4")]
    [InlineData("MaskSize", "7")]
    [InlineData("MaskSize", "NaN")]
    [InlineData("MaskSize", true)]
    [InlineData("DistanceType", "L12")]
    [InlineData("DistanceType", "l12")]
    [InlineData("DistanceType", "Cosine")]
    [InlineData("DistanceType", "Fair")]
    [InlineData("DistanceType", "")]
    [InlineData("DistanceType", "   ")]
    [InlineData("DistanceType", 123)]
    [InlineData("Threshold", -0.01)]
    [InlineData("Threshold", 255.01)]
    [InlineData("Threshold", "NaN")]
    [InlineData("Threshold", "Infinity")]
    [InlineData("Threshold", "-Infinity")]
    [InlineData("Threshold", "∞")]
    [InlineData("Threshold", "127,5")]
    [InlineData("MaxDistanceLimit", -1.0)]
    [InlineData("MaxDistanceLimit", 10000.01)]
    [InlineData("MaxDistanceLimit", "NaN")]
    [InlineData("MaxDistanceLimit", "-Infinity")]
    [InlineData("MaxDistanceLimit", "∞")]
    [InlineData("Signed", "yes")]
    [InlineData("Signed", 1)]
    [InlineData("Invert", "1")]
    [InlineData("Normalize", 0)]
    [InlineData("ValidateAnalyticAccuracy", "invalid")]
    public async Task ValidateParameters_AndExecuteAsync_WithInvalidParameters_ShouldFailClosed(
        string paramName,
        object invalidValue)
    {
        var sut = new DistanceTransformOperator(NullLogger<DistanceTransformOperator>.Instance);
        var op = CreateOperator();
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, "string", invalidValue));

        DistanceTransformCore.TryParseParameters(op, out _, out var coreError).Should().BeFalse();
        coreError.Should().NotBeNullOrWhiteSpace();

        var validation = sut.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().NotBeEmpty();

        var execResult = await sut.ExecuteAsync(op, null);
        execResult.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void TryResolveNativeThreshold_Across8U16U32F_ShouldScaleByNominalDomainAndKeepConstantWhiteAsForeground()
    {
        // 1. CV_8U: constant all-white (255) with Threshold=127 must remain foreground (255), NOT invert to 0!
        DistanceTransformCore.TryResolveNativeThreshold("CV_8U", 127.0, 255.0, 255.0, out var thr8, out var err8)
            .Should().BeTrue(err8);
        thr8.Should().Be(127.0);
        DistanceTransformCore.BinarizePixel(255.0, thr8).Should().Be(255);
        DistanceTransformCore.BinarizePixel(0.0, thr8).Should().Be(0);

        // 2. CV_16U: nominal [0, 65535] proportional scaling; constant all-white (65535) must remain foreground (255)!
        DistanceTransformCore.TryResolveNativeThreshold("CV_16U", 127.0, 65535.0, 65535.0, out var thr16, out var err16)
            .Should().BeTrue(err16);
        thr16.Should().BeApproximately(127.0 / 255.0 * 65535.0, 1e-9);
        DistanceTransformCore.BinarizePixel(65535.0, thr16).Should().Be(255);
        DistanceTransformCore.BinarizePixel(40000.0, thr16).Should().Be(255);
        DistanceTransformCore.BinarizePixel(10000.0, thr16).Should().Be(0);
        DistanceTransformCore.BinarizePixel(0.0, thr16).Should().Be(0);

        // 3. CV_32F standard [0, 1] unit float domain: constant all-white (1.0f) must remain foreground (255)!
        DistanceTransformCore.TryResolveNativeThreshold("CV_32F", 127.0, 1.0, 1.0, out var thr32Unit, out var err32Unit)
            .Should().BeTrue(err32Unit);
        thr32Unit.Should().BeApproximately(127.0 / 255.0, 1e-9);
        DistanceTransformCore.BinarizePixel(1.0, thr32Unit).Should().Be(255);
        DistanceTransformCore.BinarizePixel(0.8, thr32Unit).Should().Be(255);
        DistanceTransformCore.BinarizePixel(0.2, thr32Unit).Should().Be(0);
        DistanceTransformCore.BinarizePixel(0.0, thr32Unit).Should().Be(0);

        // 4. CV_32F wide [0, 255] positive float domain: constant all-white (255.0f) must remain foreground (255)!
        DistanceTransformCore.TryResolveNativeThreshold("CV_32F", 127.0, 255.0, 255.0, out var thr32Byte, out var err32Byte)
            .Should().BeTrue(err32Byte);
        thr32Byte.Should().BeApproximately(127.0, 1e-9);
        DistanceTransformCore.BinarizePixel(255.0, thr32Byte).Should().Be(255);
        DistanceTransformCore.BinarizePixel(50.0, thr32Byte).Should().Be(0);

        // 5. CV_32F ultra-wide [0, 65535] float domain
        DistanceTransformCore.TryResolveNativeThreshold("CV_32F", 127.0, 0.0, 65535.0, out var thr32Wide, out var err32Wide)
            .Should().BeTrue(err32Wide);
        thr32Wide.Should().BeApproximately(127.0 / 255.0 * 65535.0, 1e-6);
        DistanceTransformCore.BinarizePixel(65535.0, thr32Wide).Should().Be(255);

        // 6. Boundary Threshold=255 should exclude max pixel (strictly >), and Threshold=0 should include positive pixels
        DistanceTransformCore.TryResolveNativeThreshold("CV_16U", 255.0, 65535.0, 65535.0, out var thr16Max, out _).Should().BeTrue();
        DistanceTransformCore.BinarizePixel(65535.0, thr16Max).Should().Be(0);
        DistanceTransformCore.TryResolveNativeThreshold("CV_32F", 0.0, 1.0, 1.0, out var thr32Min, out _).Should().BeTrue();
        DistanceTransformCore.BinarizePixel(1.0, thr32Min).Should().Be(255);
        DistanceTransformCore.BinarizePixel(0.0, thr32Min).Should().Be(0);
    }

    [Theory]
    [InlineData("CV_32F", double.NaN, 1.0)]
    [InlineData("CV_32F", 0.0, double.NaN)]
    [InlineData("CV_32F", double.NegativeInfinity, 1.0)]
    [InlineData("CV_32F", 0.0, double.PositiveInfinity)]
    [InlineData("CV_32F", 5.0, 2.0)]
    [InlineData("CV_64F", 0.0, 1.0)]
    [InlineData("CV_16S", 0.0, 100.0)]
    public void TryResolveNativeThreshold_WithNonFiniteOrUnsupportedDepth_ShouldFailClosed(
        string depth,
        double minVal,
        double maxVal)
    {
        DistanceTransformCore.TryResolveNativeThreshold(depth, 127.0, minVal, maxVal, out _, out var error)
            .Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(false, DistanceTransformMetric.Euclidean, 0.0)]
    [InlineData(true, DistanceTransformMetric.Euclidean, 0.0)]
    [InlineData(false, DistanceTransformMetric.Manhattan, 0.0)]
    [InlineData(true, DistanceTransformMetric.Manhattan, 0.0)]
    [InlineData(true, DistanceTransformMetric.Chessboard, 25.0)]
    internal void ComputeManagedDistanceField_OnAllBackgroundAndAllForegroundMasks_ShouldBeFiniteAndBounded(
        bool signed,
        DistanceTransformMetric metric,
        double maxLimit)
    {
        const int width = 40;
        const int height = 30;
        var parameters = new DistanceTransformParameters(
            Metric: metric,
            CanonicalDistanceType: metric.ToString(),
            MaskSize: 5,
            EffectiveOpenCvMaskSize: metric == DistanceTransformMetric.Euclidean ? 5 : 3,
            Signed: signed,
            Threshold: 127.0,
            Invert: false,
            Normalize: false,
            MaxDistanceLimit: maxLimit,
            ValidateAnalyticAccuracy: false);

        // 1. All-background (all 0)
        var allZero = new byte[width * height];
        var bgSummary = DistanceTransformCore.ComputeManagedDistanceField(allZero, width, height, parameters);
        bgSummary.Occupancy.Should().Be(DistanceMaskOccupancy.AllBackground);
        bgSummary.HasZeroReference.Should().BeTrue();
        bgSummary.MinDistance.Should().Be(0.0);
        bgSummary.MaxDistance.Should().Be(0.0);
        bgSummary.MeanDistance.Should().Be(0.0);
        bgSummary.DistanceMap.Should().OnlyContain(v => float.IsFinite(v) && v == 0.0f);

        // 2. All-foreground (all 255)
        var allFg = Enumerable.Repeat((byte)255, width * height).ToArray();
        var fgSummary = DistanceTransformCore.ComputeManagedDistanceField(allFg, width, height, parameters);
        fgSummary.Occupancy.Should().Be(DistanceMaskOccupancy.AllForeground);
        fgSummary.HasZeroReference.Should().BeFalse();

        var expectedBound = metric switch
        {
            DistanceTransformMetric.Manhattan => (double)(width + height), // 70
            DistanceTransformMetric.Chessboard => Math.Max(width, height), // 40
            _ => Math.Sqrt((width * width) + (height * height)) // 50
        };
        if (maxLimit > 0.0)
        {
            expectedBound = Math.Min(expectedBound, maxLimit);
        }

        double.IsFinite(fgSummary.MaxDistance).Should().BeTrue();
        double.IsFinite(fgSummary.MinDistance).Should().BeTrue();
        double.IsFinite(fgSummary.MeanDistance).Should().BeTrue();
        fgSummary.MaxDistance.Should().BeApproximately(expectedBound, 1e-4);
        fgSummary.MinDistance.Should().BeApproximately(expectedBound, 1e-4);
        fgSummary.DistanceMap.Should().OnlyContain(v => float.IsFinite(v) && Math.Abs(v) <= 100.0f);
    }

    [Fact]
    public void ComputeManagedDistanceField_SignedMixedMaskWithMaxDistanceLimit_ShouldProduceBoundedSymmetricTsdfAndPointCompatiblePosition()
    {
        const int width = 21;
        const int height = 21;
        var mask = new byte[width * height];
        for (var y = 7; y <= 13; y++)
        {
            for (var x = 7; x <= 13; x++)
            {
                mask[(y * width) + x] = 255;
            }
        }

        var parameters = new DistanceTransformParameters(
            Metric: DistanceTransformMetric.Manhattan,
            CanonicalDistanceType: "Manhattan",
            MaskSize: 5,
            EffectiveOpenCvMaskSize: 3,
            Signed: true,
            Threshold: 127.0,
            Invert: false,
            Normalize: true,
            MaxDistanceLimit: 4.0,
            ValidateAnalyticAccuracy: false);

        var summary = DistanceTransformCore.ComputeManagedDistanceField(mask, width, height, parameters);

        summary.Occupancy.Should().Be(DistanceMaskOccupancy.Mixed);
        summary.HasZeroReference.Should().BeTrue();
        summary.MaxDistance.Should().Be(4.0);
        summary.MinDistance.Should().Be(-4.0);
        summary.MaxLocation.Should().BeOfType<Position>();
        summary.MaxLocation.Should().Be(new Position(10, 10));

        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Point, summary.MaxLocation, out var reason)
            .Should().BeTrue(reason);
    }

    [Fact]
    public void ComputeVisualizationTransform_AcrossConstantAndSignedRanges_ShouldAlwaysRemainFinite()
    {
        // Constant 0 (all-background)
        DistanceTransformCore.ComputeVisualizationTransform(0.0, 0.0, normalize: false)
            .Should().Be((0.0, 0.0));
        DistanceTransformCore.ComputeVisualizationTransform(0.0, 0.0, normalize: true)
            .Should().Be((0.0, 0.0));

        // Constant positive (all-foreground)
        DistanceTransformCore.ComputeVisualizationTransform(50.0, 50.0, normalize: true)
            .Should().Be((0.0, 255.0));
        var (constScale, constShift) = DistanceTransformCore.ComputeVisualizationTransform(50.0, 50.0, normalize: false);
        double.IsFinite(constScale).Should().BeTrue();
        ((50.0 * constScale) + constShift).Should().BeApproximately(255.0, 1e-9);

        // Signed negative-to-positive range
        var (normScale, normShift) = DistanceTransformCore.ComputeVisualizationTransform(-30.0, 20.0, normalize: true);
        ((-30.0 * normScale) + normShift).Should().BeApproximately(0.0, 1e-9);
        ((20.0 * normScale) + normShift).Should().BeApproximately(255.0, 1e-9);

        // Signed non-normalized with maxVal <= 0
        DistanceTransformCore.ComputeVisualizationTransform(-20.0, 0.0, normalize: false)
            .Should().Be((0.0, 0.0));
    }

    [Fact]
    public async Task ExecuteAsync_CancellationTokenCanceled_ShouldThrowOperationCanceledException()
    {
        var sut = new DistanceTransformOperator(NullLogger<DistanceTransformOperator>.Instance);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => sut.ExecuteAsync(CreateOperator(), null, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void TryParseParameters_DuplicateCasingAndDeclaredValidateAnalyticAccuracy_ShouldBehaveCorrectly()
    {
        var op = CreateOperator();
        op.AddParameter(TestHelpers.CreateParameter("MaskSize", 3, "int"));
        op.AddParameter(TestHelpers.CreateParameter("masksize", 5, "int"));
        DistanceTransformCore.TryParseParameters(op, out _, out var err).Should().BeFalse();
        err.Should().Contain("Duplicate");

        var paramNames = typeof(DistanceTransformOperator)
            .GetCustomAttributes(typeof(ClearVision.Product.Core.Attributes.OperatorParamAttribute), false)
            .Cast<ClearVision.Product.Core.Attributes.OperatorParamAttribute>()
            .Select(p => p.Name);
        paramNames.Should().Contain("ValidateAnalyticAccuracy");
    }

    private static Operator CreateOperator() =>
        new("DistanceTransform", OperatorType.DistanceTransform, 0, 0);
}
