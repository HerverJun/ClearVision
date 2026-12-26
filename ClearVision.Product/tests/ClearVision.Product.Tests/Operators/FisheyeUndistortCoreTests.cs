using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class FisheyeUndistortCoreTests
{
    [Fact]
    public void TryParseParameters_WithDefaults_ShouldMatchDeclaredOperatorParamDefaults()
    {
        var op = CreateOperator();

        FisheyeUndistortCore.TryParseParameters(op, out var parsed, out var error).Should().BeTrue(error);
        parsed.UseLut.Should().Be(FisheyeUndistortCore.DefaultUseLut);
        parsed.LutCacheSize.Should().Be(FisheyeUndistortCore.DefaultLutCacheSize);
        parsed.Balance.Should().Be(FisheyeUndistortCore.DefaultBalance);
        parsed.NewImageSizeFactor.Should().Be(FisheyeUndistortCore.DefaultNewImageSizeFactor);

        var paramAttrs = typeof(FisheyeUndistortOperator)
            .GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .ToDictionary(a => a.Name, StringComparer.Ordinal);

        paramAttrs["UseLut"].DefaultValue.Should().Be(FisheyeUndistortCore.DefaultUseLut);
        paramAttrs["LutCacheSize"].DefaultValue.Should().Be(FisheyeUndistortCore.DefaultLutCacheSize);
        paramAttrs["Balance"].DefaultValue.Should().Be(FisheyeUndistortCore.DefaultBalance);
        paramAttrs["NewImageSizeFactor"].DefaultValue.Should().Be(FisheyeUndistortCore.DefaultNewImageSizeFactor);
    }

    [Theory]
    [InlineData("Balance", "NaN")]
    [InlineData("Balance", "Infinity")]
    [InlineData("Balance", "-Infinity")]
    [InlineData("Balance", "∞")]
    [InlineData("Balance", "-∞")]
    [InlineData("Balance", "not-a-number")]
    [InlineData("Balance", "0,5")]
    [InlineData("Balance", "-0.01")]
    [InlineData("Balance", "1.01")]
    [InlineData("NewImageSizeFactor", "NaN")]
    [InlineData("NewImageSizeFactor", "Infinity")]
    [InlineData("NewImageSizeFactor", "-Infinity")]
    [InlineData("NewImageSizeFactor", "∞")]
    [InlineData("NewImageSizeFactor", "0.09")]
    [InlineData("NewImageSizeFactor", "2.01")]
    [InlineData("NewImageSizeFactor", "0")]
    [InlineData("LutCacheSize", "0")]
    [InlineData("LutCacheSize", "101")]
    [InlineData("LutCacheSize", "10.5")]
    [InlineData("LutCacheSize", "NaN")]
    [InlineData("LutCacheSize", "Infinity")]
    [InlineData("UseLut", "not-a-bool")]
    public void ValidateParameters_WithNonFiniteMalformedOrOutOfRangeStrings_ShouldReject(string paramName, string rawValue)
    {
        using var sut = new FisheyeUndistortOperator(NullLogger<FisheyeUndistortOperator>.Instance);
        var op = CreateOperator((paramName, rawValue));

        FisheyeUndistortCore.ValidateParameters(op).IsValid.Should().BeFalse();
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("∞")]
    public void ValidateParameters_WithJsonElementNonFiniteLiterals_ShouldReject(string nonFiniteLiteral)
    {
        using var sut = new FisheyeUndistortOperator(NullLogger<FisheyeUndistortOperator>.Instance);
        using var doc = JsonDocument.Parse($$"""{"v": "{{nonFiniteLiteral}}"}""");
        var elem = doc.RootElement.GetProperty("v").Clone();

        sut.ValidateParameters(CreateOperator(("Balance", elem))).IsValid.Should().BeFalse();
        sut.ValidateParameters(CreateOperator(("NewImageSizeFactor", elem))).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(500)]
    public void ValidateParameters_WhenUseLutIsFalse_ShouldIgnoreInvalidLutCacheSize(int ignoredCacheSize)
    {
        using var sut = new FisheyeUndistortOperator(NullLogger<FisheyeUndistortOperator>.Instance);
        var op = CreateOperator(
            ("UseLut", false),
            ("LutCacheSize", ignoredCacheSize),
            ("Balance", 0.35),
            ("NewImageSizeFactor", 1.25));

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        FisheyeUndistortCore.TryParseParameters(op, out var parsed, out _).Should().BeTrue();
        parsed.UseLut.Should().BeFalse();

        var malformedCacheWhenLutDisabled = CreateOperator(
            ("UseLut", "false"),
            ("LutCacheSize", "not-an-int"));
        sut.ValidateParameters(malformedCacheWhenLutDisabled).IsValid.Should().BeTrue();
    }

    [Fact]
    public void TryParseParameters_UnderCommaDecimalCultureAndJsonElements_ShouldParseCultureInvariantly()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            using var doc = JsonDocument.Parse("""{"useLut": true, "cache": "24", "balance": 0.625, "scale": "1.5"}""");

            var op = CreateOperator(
                ("UseLut", doc.RootElement.GetProperty("useLut").Clone()),
                ("LutCacheSize", doc.RootElement.GetProperty("cache").Clone()),
                ("Balance", doc.RootElement.GetProperty("balance").Clone()),
                ("NewImageSizeFactor", doc.RootElement.GetProperty("scale").Clone()));

            FisheyeUndistortCore.TryParseParameters(op, out var parsed, out var error).Should().BeTrue(error);
            parsed.UseLut.Should().BeTrue();
            parsed.LutCacheSize.Should().Be(24);
            parsed.Balance.Should().BeApproximately(0.625, 1e-12);
            parsed.NewImageSizeFactor.Should().BeApproximately(1.5, 1e-12);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void TryValidateFisheyeCalibrationJson_WithValidFisheyeBundle_ShouldSucceed_AndRejectPinholeOrPreviewBundles()
    {
        var validFisheyeJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 640, height: 480);
        FisheyeUndistortCore.TryValidateFisheyeCalibrationJson(validFisheyeJson, out var bundle, out var error)
            .Should().BeTrue(error);
        bundle.CalibrationKind.Should().Be(CalibrationKindV2.FisheyeIntrinsics);
        bundle.Distortion!.Model.Should().Be(DistortionModelV2.KannalaBrandt);

        var pinholeJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: false);
        FisheyeUndistortCore.TryValidateFisheyeCalibrationJson(pinholeJson, out _, out var pinholeError)
            .Should().BeFalse();
        pinholeError.Should().Contain("FisheyeIntrinsics");

        var previewJson = validFisheyeJson.Replace("\"accepted\": true", "\"accepted\": false", StringComparison.Ordinal);
        FisheyeUndistortCore.TryValidateFisheyeCalibrationJson(previewJson, out _, out var previewError)
            .Should().BeFalse();
        previewError.Should().Contain("not accepted");
    }

    [Fact]
    public void TryValidateFisheyeBundle_WithInvalidCameraMatrixOrDistortion_ShouldRejectAllPathologicalCases()
    {
        // Non-positive focal lengths fx <= 0 or fy <= 0
        var zeroFx = CreateValidBundle();
        zeroFx.Intrinsics!.CameraMatrix[0][0] = 0.0;
        FisheyeUndistortCore.TryValidateFisheyeBundle(zeroFx, out var fxError).Should().BeFalse();
        fxError.Should().Contain("focal lengths");

        var negFy = CreateValidBundle();
        negFy.Intrinsics!.CameraMatrix[1][1] = -250.0;
        FisheyeUndistortCore.TryValidateFisheyeBundle(negFy, out _).Should().BeFalse();

        // Subnormal non-invertible focal length (1.0 / fx overflows to Infinity)
        var subnormalFx = CreateValidBundle();
        subnormalFx.Intrinsics!.CameraMatrix[0][0] = double.Epsilon;
        FisheyeUndistortCore.TryValidateFisheyeBundle(subnormalFx, out _).Should().BeFalse();

        // Non-finite entry in K
        var nanK = CreateValidBundle();
        nanK.Intrinsics!.CameraMatrix[0][2] = double.NaN;
        FisheyeUndistortCore.TryValidateFisheyeBundle(nanK, out var nanKError).Should().BeFalse();
        nanKError.Should().Contain("non-finite");

        // Singular / non-upper-triangular K (K[1][0] != 0)
        var nonUpperTriangular = CreateValidBundle();
        nonUpperTriangular.Intrinsics!.CameraMatrix[0][1] = 500.0;
        nonUpperTriangular.Intrinsics!.CameraMatrix[1][0] = 500.0;
        nonUpperTriangular.Intrinsics!.CameraMatrix[1][1] = 500.0;
        FisheyeUndistortCore.TryValidateFisheyeBundle(nonUpperTriangular, out var singularError).Should().BeFalse();
        singularError.Should().Contain("upper-triangular and non-singular");

        // Corrupted last row of K
        var badLastRow = CreateValidBundle();
        badLastRow.Intrinsics!.CameraMatrix[2][2] = 0.0;
        FisheyeUndistortCore.TryValidateFisheyeBundle(badLastRow, out var rowError).Should().BeFalse();
        rowError.Should().Contain("last row");

        // Non-4 distortion vector lengths (3 and 5)
        var threeCoeffs = CreateValidBundle();
        threeCoeffs.Distortion!.Coefficients = [0.1, 0.01, -0.001];
        FisheyeUndistortCore.TryValidateFisheyeBundle(threeCoeffs, out var lenError).Should().BeFalse();
        lenError.Should().Contain("4 distortion coefficients");

        var fiveCoeffs = CreateValidBundle();
        fiveCoeffs.Distortion!.Coefficients = [0.1, 0.01, 0.0, 0.0, 0.0];
        FisheyeUndistortCore.TryValidateFisheyeBundle(fiveCoeffs, out _).Should().BeFalse();

        // Non-finite distortion coefficients
        var infDist = CreateValidBundle();
        infDist.Distortion!.Coefficients = [0.1, double.PositiveInfinity, 0.0, 0.0];
        FisheyeUndistortCore.TryValidateFisheyeBundle(infDist, out var distFiniteError).Should().BeFalse();
        distFiniteError.Should().Contain("non-finite");

        // Wrong distortion model under FisheyeIntrinsics
        var brownModel = CreateValidBundle();
        brownModel.Distortion!.Model = DistortionModelV2.BrownConrady;
        FisheyeUndistortCore.TryValidateFisheyeBundle(brownModel, out var modelError).Should().BeFalse();
        modelError.Should().Contain(CalibrationBundleV2Json.UnsupportedDistortionModelErrorCode);
    }

    [Fact]
    public void TryValidateInputImageSize_AndTryComputeOutputSize_ShouldRejectMismatchAndDegenerateZeroRounding()
    {
        FisheyeUndistortCore.TryValidateInputImageSize(640, 480, 640, 480, out _).Should().BeTrue();
        FisheyeUndistortCore.TryValidateInputImageSize(640, 480, 320, 240, out var mismatchError).Should().BeFalse();
        mismatchError.Should().Contain("320x240").And.Contain("640x480");

        FisheyeUndistortCore.TryComputeOutputSize(320, 240, 0.5, out var outW, out var outH, out _).Should().BeTrue();
        outW.Should().Be(160);
        outH.Should().Be(120);

        // 4 * 0.1 = 0.4 -> rounds to 0 <= 0 -> must reject instead of silently clamping to 1x1
        FisheyeUndistortCore.TryComputeOutputSize(4, 240, 0.1, out _, out _, out var zeroWidthError).Should().BeFalse();
        zeroWidthError.Should().Contain("positive");

        FisheyeUndistortCore.TryComputeOutputSize(320, 3, 0.1, out _, out _, out _).Should().BeFalse();
        FisheyeUndistortCore.TryComputeOutputSize(320, 240, double.NaN, out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void BuildLutCacheKey_ShouldDifferentiateAllIntrinsicDistortionSizeAndSub1e4BalanceVariations()
    {
        double[][] kBase =
        [
            [420.0, 0.0, 320.0],
            [0.0, 420.0, 240.0],
            [0.0, 0.0, 1.0]
        ];
        double[] dBase = [-0.08, 0.015, -0.002, 0.0004];

        var baselineKey = FisheyeUndistortCore.BuildLutCacheKey(kBase, dBase, 640, 480, 640, 480, 0.12341, 1.0);

        // Regression for old :F4 truncation bug (0.12341 vs 0.12344 previously collided at b=0.1234)
        var fineBalanceKey = FisheyeUndistortCore.BuildLutCacheKey(kBase, dBase, 640, 480, 640, 480, 0.12344, 1.0);
        fineBalanceKey.Should().NotBe(baselineKey);

        double[][] kShiftedCx =
        [
            [420.0, 0.0, 320.5],
            [0.0, 420.0, 240.0],
            [0.0, 0.0, 1.0]
        ];
        FisheyeUndistortCore.BuildLutCacheKey(kShiftedCx, dBase, 640, 480, 640, 480, 0.12341, 1.0)
            .Should().NotBe(baselineKey);

        double[] dShiftedK4 = [-0.08, 0.015, -0.002, 0.00045];
        FisheyeUndistortCore.BuildLutCacheKey(kBase, dShiftedK4, 640, 480, 640, 480, 0.12341, 1.0)
            .Should().NotBe(baselineKey);

        FisheyeUndistortCore.BuildLutCacheKey(kBase, dBase, 1280, 960, 640, 480, 0.12341, 0.5)
            .Should().NotBe(baselineKey);
        FisheyeUndistortCore.BuildLutCacheKey(kBase, dBase, 640, 480, 960, 720, 0.12341, 1.5)
            .Should().NotBe(baselineKey);

        // -0.0 and +0.0 must normalize to identical cache keys
        var posZeroKey = FisheyeUndistortCore.BuildLutCacheKey(kBase, dBase, 640, 480, 640, 480, +0.0, 1.0);
        var negZeroKey = FisheyeUndistortCore.BuildLutCacheKey(kBase, dBase, 640, 480, 640, 480, -0.0, 1.0);
        negZeroKey.Should().Be(posZeroKey);
    }

    [Fact]
    public void TryResolveCalibrationData_ShouldPreferInputPortOverInlineParameterAndRejectEmpty()
    {
        var opWithInline = CreateOperator(("CalibrationData", "{\"inline\":true}"));

        FisheyeUndistortCore.TryResolveCalibrationData(
                opWithInline,
                new Dictionary<string, object> { ["CalibrationData"] = "{\"port\":true}" },
                out var resolvedFromPort,
                out _)
            .Should().BeTrue();
        resolvedFromPort.Should().Be("{\"port\":true}");

        FisheyeUndistortCore.TryResolveCalibrationData(opWithInline, null, out var resolvedInline, out _)
            .Should().BeTrue();
        resolvedInline.Should().Be("{\"inline\":true}");

        var emptyOp = CreateOperator(("CalibrationData", "   "));
        FisheyeUndistortCore.TryResolveCalibrationData(emptyOp, null, out _, out var emptyError)
            .Should().BeFalse();
        emptyError.Should().Contain("Calibration data is required");
    }

    [Fact]
    public async Task ExecuteAsync_PureManagedGuards_ShouldHandleCancellationInvalidParamsAndDisposedOperator()
    {
        var sut = new FisheyeUndistortOperator(NullLogger<FisheyeUndistortOperator>.Instance);

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var cancelOp = CreateOperator();
            Func<Task> act = () => sut.ExecuteAsync(cancelOp, null, cts.Token);
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        var invalidParamOp = CreateOperator(("Balance", "NaN"));
        var badParamResult = await sut.ExecuteAsync(invalidParamOp, null);
        badParamResult.IsSuccess.Should().BeFalse();
        badParamResult.ErrorMessage.Should().Contain("Balance");

        sut.Dispose();
        var afterDisposeResult = await sut.ExecuteAsync(CreateOperator(), null);
        afterDisposeResult.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void FisheyeUndistortOperator_Metadata_ShouldDeclareVersionGenerationDependenciesAndLutParameterRule()
    {
        var operatorType = typeof(FisheyeUndistortOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.2.0");

        var contractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(FisheyeUndistortImageContractProvider));

        var depAttrs = operatorType.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false).ToArray();
        var depTypes = depAttrs.Where(a => a.DependencyType != null).Select(a => a.DependencyType!).ToArray();
        depTypes.Should().Contain(typeof(FisheyeUndistortCore));
        depTypes.Should().Contain(typeof(FisheyeUndistortImageContractProvider));
        depTypes.Should().Contain(typeof(ImageContractVariantFactory));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        depTypes.Should().Contain(typeof(IntrinsicsCalibrationRuntimeFactory));
        depTypes.Should().Contain(typeof(CalibrationBundleV2Json));
        depTypes.Should().Contain(typeof(CalibrationBundleV2Helpers));
        depAttrs.Select(a => a.SourcePath).Should().Contain("ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs");

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToDictionary(r => r.Parameter, StringComparer.Ordinal);

        rules.Should().ContainKey("LutCacheSize");
        var cacheRule = rules["LutCacheSize"];
        cacheRule.DisabledWhenAll.Should().Equal("UseLut==false");
        cacheRule.HiddenWhenAll.Should().Equal("UseLut==false");
        cacheRule.IgnoredWhenAll.Should().Equal("UseLut==false");
        cacheRule.ReasonCode.Should().Be("FISHEYE_UNDISTORT_CACHE_SIZE_ONLY_WHEN_LUT_ENABLED");

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.FisheyeUndistort)!;

        var disabledStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?> { ["UseLut"] = false })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.Ordinal);
        disabledStates["LutCacheSize"].EffectiveDisabled.Should().BeTrue();
        disabledStates["LutCacheSize"].EffectiveVisible.Should().BeFalse();
        disabledStates["LutCacheSize"].EffectiveIgnored.Should().BeTrue();

        var enabledStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?> { ["UseLut"] = true })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.Ordinal);
        enabledStates["LutCacheSize"].EffectiveDisabled.Should().BeFalse();
        enabledStates["LutCacheSize"].EffectiveVisible.Should().BeTrue();
        enabledStates["LutCacheSize"].EffectiveIgnored.Should().BeFalse();
    }

    [Fact]
    public void FisheyeUndistortImageContractProvider_ShouldDeclare28ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var provider = new FisheyeUndistortImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.FisheyeUndistort,
            Array.Empty<string>(),
            OperatorLifecycle.Stable);

        contracts.Should().HaveCount(1);
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.ImplicitConversionPolicy.Should().Be("None").And.NotContain("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().OnlyContain(v => v.Mode == "Default");
        contract.Variants.Should().OnlyContain(v => v.Verification != ImageContractVerification.Unknown);
        contract.Variants.Should().OnlyContain(v => !v.ConversionPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase));

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(15);
        allowed.Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedSupport);
        allowed.Select(v => v.Depth).Distinct().Should().BeEquivalentTo(["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"]);
        allowed.Select(v => v.Channels).Distinct().Should().BeEquivalentTo([1, 3, 4]);

        foreach (var fp in allowed.Where(v => v.Depth is "CV_32F" or "CV_64F"))
        {
            fp.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
            fp.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
        }

        var rejected2Ch = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected && v.Channels == 2 && v.Depth is not ("CV_8S" or "CV_32S")).ToArray();
        rejected2Ch.Should().HaveCount(5);
        rejected2Ch.Should().OnlyContain(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        var rejectedDepth = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected && v.Depth is "CV_8S" or "CV_32S").ToArray();
        rejectedDepth.Should().HaveCount(8);
        rejectedDepth.Should().OnlyContain(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Theory]
    [InlineData("Balance", true)]
    [InlineData("Balance", false)]
    [InlineData("Balance", "1,000")]
    [InlineData("NewImageSizeFactor", true)]
    [InlineData("NewImageSizeFactor", false)]
    [InlineData("NewImageSizeFactor", "1,000")]
    [InlineData("LutCacheSize", true)]
    [InlineData("LutCacheSize", false)]
    [InlineData("LutCacheSize", "1,000")]
    public void ValidateParameters_WithBoolOrThousandsCommaStrings_ShouldReject(string paramName, object rawValue)
    {
        var op = CreateOperator((paramName, rawValue));
        FisheyeUndistortCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryComputeOutputSize_WhenExceedingMaximumDimensionOrPixelBudget_ShouldReject()
    {
        FisheyeUndistortCore.TryComputeOutputSize(20000, 1000, 2.0, out _, out _, out var dimError).Should().BeFalse();
        dimError.Should().Contain("exceeds maximum");

        FisheyeUndistortCore.TryComputeOutputSize(20000, 20000, 1.0, out _, out _, out var pixelError).Should().BeFalse();
        pixelError.Should().Contain("exceeds maximum");
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlace_AllowExtensionKeys_AndRejectCaseConflicts()
    {
        var imageSentinel = new object();
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["image"] = imageSentinel,
            ["calibrationdata"] = "{\"ok\":true}",
            ["Balance"] = 0.25,
            ["UseLut"] = true,
            ["__spatial_context__"] = new object()
        };

        FisheyeUndistortCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue(error);
        inputs.Should().ContainKey("Image").And.NotContainKey("image");
        inputs["Image"].Should().BeSameAs(imageSentinel);
        inputs.Should().ContainKey("CalibrationData").And.NotContainKey("calibrationdata");
        inputs["CalibrationData"].Should().Be("{\"ok\":true}");
        inputs.Should().ContainKey("Balance");
        inputs.Should().ContainKey("UseLut");
        inputs.Should().ContainKey("__spatial_context__");

        var imageConflict = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Image"] = imageSentinel,
            ["image"] = imageSentinel
        };
        FisheyeUndistortCore.TryNormalizeInputPorts(imageConflict, out var imgConflictError).Should().BeFalse();
        imgConflictError.Should().Contain("Image");

        var calConflict = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Image"] = imageSentinel,
            ["CalibrationData"] = "{}",
            ["calibrationdata"] = "{}"
        };
        FisheyeUndistortCore.TryNormalizeInputPorts(calConflict, out var calConflictError).Should().BeFalse();
        calConflictError.Should().Contain("CalibrationData");
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    private static CalibrationBundleV2 CreateValidBundle() => new()
    {
        SchemaVersion = 2,
        CalibrationKind = CalibrationKindV2.FisheyeIntrinsics,
        TransformModel = TransformModelV2.None,
        SourceFrame = "image",
        TargetFrame = "imageUndistorted",
        ImageSize = new CalibrationImageSizeV2 { Width = 640, Height = 480 },
        Intrinsics = new CalibrationIntrinsicsV2
        {
            CameraMatrix =
            [
                [420.0, 0.0, 320.0],
                [0.0, 420.0, 240.0],
                [0.0, 0.0, 1.0]
            ]
        },
        Distortion = new CalibrationDistortionV2
        {
            Model = DistortionModelV2.KannalaBrandt,
            Coefficients = [-0.08, 0.015, -0.002, 0.0004]
        },
        Quality = new CalibrationQualityV2
        {
            Accepted = true,
            MeanError = 0.12,
            MaxError = 0.25,
            InlierCount = 20,
            TotalSampleCount = 20
        }
    };

    [Fact]
    public void FisheyeUndistort_ShouldDeclareCalibrationDataParam_AndAcceptJsonElementPort()
    {
        var paramAttrs = typeof(FisheyeUndistortOperator)
            .GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .ToDictionary(a => a.Name, StringComparer.Ordinal);
        paramAttrs.Should().ContainKey("CalibrationData");
        paramAttrs["CalibrationData"].DataType.Should().Be("string");

        var json = CalibrationBundleV2Json.Serialize(CreateValidBundle());
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json));
        var op = CreateOperator();
        var inputs = new Dictionary<string, object> { ["CalibrationData"] = doc.RootElement.Clone() };
        FisheyeUndistortCore.TryResolveCalibrationData(op, inputs, out var resolved, out var err).Should().BeTrue(err);
        resolved.Should().Be(json);
    }
}
