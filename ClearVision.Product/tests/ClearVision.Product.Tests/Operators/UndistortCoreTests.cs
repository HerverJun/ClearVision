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
public class UndistortCoreTests
{
    [Fact]
    public void TryParseParameters_WithDefaults_ShouldMatchDeclaredOperatorParamDefaults()
    {
        var op = CreateOperator();

        UndistortCore.TryParseParameters(op, out var parsed, out var error).Should().BeTrue(error);
        parsed.UseLut.Should().Be(UndistortCore.DefaultUseLut);
        parsed.LutCacheSize.Should().Be(UndistortCore.DefaultLutCacheSize);
        parsed.InlineCalibrationData.Should().BeNull();

        var paramAttrs = typeof(UndistortOperator)
            .GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .ToDictionary(a => a.Name, StringComparer.Ordinal);

        paramAttrs.Should().ContainKeys("CalibrationData", "UseLut", "LutCacheSize");
        paramAttrs["CalibrationData"].DefaultValue.Should().Be(UndistortCore.DefaultCalibrationData);
        paramAttrs["CalibrationData"].IsRequired.Should().BeFalse();
        paramAttrs["CalibrationData"].DataType.Should().Be("string");
        paramAttrs["UseLut"].DefaultValue.Should().Be(UndistortCore.DefaultUseLut);
        paramAttrs["UseLut"].DataType.Should().Be("bool");
        paramAttrs["LutCacheSize"].DefaultValue.Should().Be(UndistortCore.DefaultLutCacheSize);
        paramAttrs["LutCacheSize"].Min.Should().Be(UndistortCore.MinLutCacheSize);
        paramAttrs["LutCacheSize"].Max.Should().Be(UndistortCore.MaxLutCacheSize);
        paramAttrs["LutCacheSize"].DataType.Should().Be("int");
    }

    [Fact]
    public void UndistortOperator_Metadata_ShouldDeclareVersionDependenciesSingleRulePerParamAndConstraints()
    {
        var operatorType = typeof(UndistortOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var contractProviderAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractProviderAttr.Should().NotBeNull();
        contractProviderAttr!.ProviderType.Should().Be(typeof(UndistortImageContractProvider));

        var depAttrs = operatorType.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false).ToArray();
        var depTypes = depAttrs.Where(a => a.DependencyType != null).Select(a => a.DependencyType!).ToArray();
        depTypes.Should().Contain(
        [
            typeof(UndistortCore),
            typeof(UndistortImageContractProvider),
            typeof(ImageContractVariantFactory),
            typeof(IntrinsicsCalibrationRuntimeFactory),
            typeof(CalibrationBundleV2Json),
            typeof(CalibrationBundleV2Helpers)
        ]);
        depAttrs.Select(a => a.SourcePath)
            .Should().Contain("ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs");

        var ruleAttrs = operatorType.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray();
        ruleAttrs.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);

        var rules = ruleAttrs.ToDictionary(r => r.Parameter, StringComparer.Ordinal);
        rules.Should().ContainKeys("CalibrationData", "LutCacheSize");

        var calRule = rules["CalibrationData"];
        calRule.RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        calRule.SatisfiedByInputPorts.Should().Equal("CalibrationData");
        calRule.ReasonCode.Should().Be("UNDISTORT_CALIBRATION_FROM_PORT_OR_PARAM");

        var cacheRule = rules["LutCacheSize"];
        cacheRule.DisabledWhenAll.Should().Equal("UseLut==false");
        cacheRule.HiddenWhenAll.Should().Equal("UseLut==false");
        cacheRule.IgnoredWhenAll.Should().Equal("UseLut==false");
        cacheRule.ReasonCode.Should().Be("UNDISTORT_CACHE_SIZE_ONLY_WHEN_LUT_ENABLED");

        var metadata = new OperatorFactory().GetMetadata(OperatorType.Undistort)!;

        var disabledStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["UseLut"] = false })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.Ordinal);
        disabledStates["LutCacheSize"].EffectiveDisabled.Should().BeTrue();
        disabledStates["LutCacheSize"].EffectiveVisible.Should().BeFalse();
        disabledStates["LutCacheSize"].EffectiveIgnored.Should().BeTrue();
        disabledStates["CalibrationData"].EffectiveRequired.Should().BeFalse();
        OperatorParameterConstraintEvaluator.IsSatisfiedByInputPort(
                disabledStates["CalibrationData"].Constraint,
                new HashSet<string>(StringComparer.Ordinal) { "CalibrationData" })
            .Should().BeTrue();

        var enabledStates = OperatorParameterConstraintEvaluator.ResolveStates(
                metadata,
                new Dictionary<string, object?> { ["UseLut"] = true })
            .ToDictionary(s => s.Constraint.Parameter, StringComparer.Ordinal);
        enabledStates["LutCacheSize"].EffectiveDisabled.Should().BeFalse();
        enabledStates["LutCacheSize"].EffectiveVisible.Should().BeTrue();
        enabledStates["LutCacheSize"].EffectiveIgnored.Should().BeFalse();
    }

    [Theory]
    [InlineData("LutCacheSize", "0")]
    [InlineData("LutCacheSize", "-1")]
    [InlineData("LutCacheSize", "101")]
    [InlineData("LutCacheSize", "16.5")]
    [InlineData("LutCacheSize", "16.0")]
    [InlineData("LutCacheSize", "1,5")]
    [InlineData("LutCacheSize", "16,0")]
    [InlineData("LutCacheSize", "NaN")]
    [InlineData("LutCacheSize", "Infinity")]
    [InlineData("LutCacheSize", "-Infinity")]
    [InlineData("LutCacheSize", "∞")]
    [InlineData("LutCacheSize", "-∞")]
    [InlineData("LutCacheSize", "not-an-int")]
    [InlineData("UseLut", "not-a-bool")]
    [InlineData("UseLut", "1")]
    [InlineData("UseLut", "NaN")]
    [InlineData("CalibrationData", "{invalid-json")]
    public void ValidateParameters_WithNonFiniteMalformedOrOutOfRangeStrings_ShouldReject(string paramName, string rawValue)
    {
        using var sut = new UndistortOperator(NullLogger<UndistortOperator>.Instance);
        var op = CreateOperator((paramName, rawValue));

        UndistortCore.ValidateParameters(op).IsValid.Should().BeFalse();
        sut.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryParseParameters_UnderCommaDecimalCultureAndJsonElements_ShouldParseInvariantlyAndRejectNonFiniteOrFractional()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var validPinholeJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: false, width: 640, height: 480);

            using var doc = JsonDocument.Parse(
                """{"useLut": true, "cacheStr": "32", "cacheNum": 24, "badFrac": 16.5, "badComma": "1,5", "badInf": "∞", "badNan": "NaN"}""");

            UndistortCore.TryParseStrictBool(doc.RootElement.GetProperty("useLut"), out var parsedBool).Should().BeTrue();
            parsedBool.Should().BeTrue();
            UndistortCore.TryParseStrictInt(doc.RootElement.GetProperty("cacheNum"), out var parsedNum).Should().BeTrue();
            parsedNum.Should().Be(24);
            UndistortCore.TryParseStrictInt(doc.RootElement.GetProperty("cacheStr"), out var parsedStr).Should().BeTrue();
            parsedStr.Should().Be(32);

            UndistortCore.TryParseStrictInt(doc.RootElement.GetProperty("badFrac"), out _).Should().BeFalse();
            UndistortCore.TryParseStrictInt(doc.RootElement.GetProperty("badComma"), out _).Should().BeFalse();
            UndistortCore.TryParseStrictInt(doc.RootElement.GetProperty("badInf"), out _).Should().BeFalse();
            UndistortCore.TryParseStrictInt(doc.RootElement.GetProperty("badNan"), out _).Should().BeFalse();
            UndistortCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
            UndistortCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();

            var validOp = CreateOperator(
                ("UseLut", doc.RootElement.GetProperty("useLut").Clone()),
                ("LutCacheSize", doc.RootElement.GetProperty("cacheStr").Clone()),
                ("CalibrationData", validPinholeJson));

            UndistortCore.TryParseParameters(validOp, out var parsed, out var error).Should().BeTrue(error);
            parsed.UseLut.Should().BeTrue();
            parsed.LutCacheSize.Should().Be(32);
            parsed.InlineCalibrationData.Should().Be(validPinholeJson);

            var commaOp = CreateOperator(("LutCacheSize", doc.RootElement.GetProperty("badComma").Clone()));
            UndistortCore.ValidateParameters(commaOp).IsValid.Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void ValidateParameters_WithInlineCalibrationData_ShouldAllowBlankAndValidateNonBlankPinholeBundle()
    {
        using var sut = new UndistortOperator(NullLogger<UndistortOperator>.Instance);

        sut.ValidateParameters(CreateOperator(("CalibrationData", ""))).IsValid.Should().BeTrue();
        sut.ValidateParameters(CreateOperator(("CalibrationData", "   "))).IsValid.Should().BeTrue();

        var validPinhole = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: false);
        sut.ValidateParameters(CreateOperator(("CalibrationData", validPinhole))).IsValid.Should().BeTrue();

        var fisheyeBundle = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true);
        sut.ValidateParameters(CreateOperator(("CalibrationData", fisheyeBundle))).IsValid.Should().BeFalse();

        var previewBundle = CalibrationBundleV2TestData.CreatePreviewBundleJson();
        sut.ValidateParameters(CreateOperator(("CalibrationData", previewBundle))).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-10")]
    [InlineData("500")]
    [InlineData("16.5")]
    [InlineData("NaN")]
    [InlineData("not-an-int")]
    public void ValidateParameters_WhenUseLutIsFalse_ShouldIgnoreInvalidLutCacheSize(string ignoredCacheSize)
    {
        using var sut = new UndistortOperator(NullLogger<UndistortOperator>.Instance);
        var op = CreateOperator(
            ("UseLut", false),
            ("LutCacheSize", ignoredCacheSize));

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        UndistortCore.TryParseParameters(op, out var parsed, out var error).Should().BeTrue(error);
        parsed.UseLut.Should().BeFalse();
    }

    [Fact]
    public void TryValidatePinholeBundle_ShouldRejectPathologicalMatricesAndQuality_AndSupportBrownConradyAndNone()
    {
        // Valid BrownConrady coefficient lengths: {0, 4, 5, 8, 12, 14}
        foreach (var validLength in new[] { 0, 4, 5, 8, 12, 14 })
        {
            var validBrown = CreateValidPinholeBundle();
            validBrown.Distortion!.Coefficients = Enumerable.Repeat(0.001, validLength).ToArray();
            UndistortCore.TryValidatePinholeBundle(validBrown, out var validErr).Should().BeTrue(validErr);
        }

        // Invalid BrownConrady coefficient lengths
        foreach (var invalidLength in new[] { 1, 2, 3, 6, 7, 9, 13, 15 })
        {
            var badBrown = CreateValidPinholeBundle();
            badBrown.Distortion!.Coefficients = new double[invalidLength];
            UndistortCore.TryValidatePinholeBundle(badBrown, out var lenErr).Should().BeFalse();
            lenErr.Should().Contain("BrownConrady");
        }

        // DistortionModelV2.None: empty or all near-zero finite coefficients allowed; non-zero or non-finite rejected
        var noneEmpty = CreateValidPinholeBundle();
        noneEmpty.Distortion = new CalibrationDistortionV2 { Model = DistortionModelV2.None, Coefficients = [] };
        UndistortCore.TryValidatePinholeBundle(noneEmpty, out var noneErr1).Should().BeTrue(noneErr1);

        var noneNearZero = CreateValidPinholeBundle();
        noneNearZero.Distortion = new CalibrationDistortionV2
        {
            Model = DistortionModelV2.None,
            Coefficients = [0.0, -0.0, 1e-12, -1e-12, 0.0]
        };
        UndistortCore.TryValidatePinholeBundle(noneNearZero, out var noneErr2).Should().BeTrue(noneErr2);

        var noneNonZero = CreateValidPinholeBundle();
        noneNonZero.Distortion = new CalibrationDistortionV2
        {
            Model = DistortionModelV2.None,
            Coefficients = [0.0, 0.02, 0.0, 0.0]
        };
        UndistortCore.TryValidatePinholeBundle(noneNonZero, out var noneNonZeroErr).Should().BeFalse();
        noneNonZeroErr.Should().Contain("near-zero");

        // Non-finite distortion coefficient
        var nonFiniteDist = CreateValidPinholeBundle();
        nonFiniteDist.Distortion!.Coefficients = [0.1, double.NaN, 0.0, 0.0, 0.0];
        UndistortCore.TryValidatePinholeBundle(nonFiniteDist, out var distFiniteErr).Should().BeFalse();
        distFiniteErr.Should().Contain("non-finite");

        // Wrong distortion model (KannalaBrandt)
        var kannalaModel = CreateValidPinholeBundle();
        kannalaModel.Distortion!.Model = DistortionModelV2.KannalaBrandt;
        kannalaModel.Distortion.Coefficients = [0.1, 0.01, 0.0, 0.0];
        UndistortCore.TryValidatePinholeBundle(kannalaModel, out var modelErr).Should().BeFalse();
        modelErr.Should().Contain(CalibrationBundleV2Json.UnsupportedDistortionModelErrorCode);

        // CameraMatrix checks: non-positive fx/fy, subnormal non-invertible fx, non-finite, lower-triangular non-zero, singular, bad last row
        var zeroFx = CreateValidPinholeBundle();
        zeroFx.Intrinsics!.CameraMatrix[0][0] = 0.0;
        UndistortCore.TryValidatePinholeBundle(zeroFx, out _).Should().BeFalse();

        var negFy = CreateValidPinholeBundle();
        negFy.Intrinsics!.CameraMatrix[1][1] = -500.0;
        UndistortCore.TryValidatePinholeBundle(negFy, out _).Should().BeFalse();

        var subnormalFx = CreateValidPinholeBundle();
        subnormalFx.Intrinsics!.CameraMatrix[0][0] = double.Epsilon;
        UndistortCore.TryValidatePinholeBundle(subnormalFx, out _).Should().BeFalse();

        var nanK = CreateValidPinholeBundle();
        nanK.Intrinsics!.CameraMatrix[1][2] = double.PositiveInfinity;
        UndistortCore.TryValidatePinholeBundle(nanK, out _).Should().BeFalse();

        var lowerTriangularNonZero = CreateValidPinholeBundle();
        lowerTriangularNonZero.Intrinsics!.CameraMatrix[1][0] = 0.01;
        UndistortCore.TryValidatePinholeBundle(lowerTriangularNonZero, out var lowerErr).Should().BeFalse();
        lowerErr.Should().Contain("upper-triangular and non-singular");

        var singularK = CreateValidPinholeBundle();
        singularK.Intrinsics!.CameraMatrix[0][1] = 500.0;
        singularK.Intrinsics!.CameraMatrix[1][0] = 500.0;
        UndistortCore.TryValidatePinholeBundle(singularK, out _).Should().BeFalse();

        var badLastRow = CreateValidPinholeBundle();
        badLastRow.Intrinsics!.CameraMatrix[2][2] = 0.0;
        UndistortCore.TryValidatePinholeBundle(badLastRow, out var rowErr).Should().BeFalse();
        rowErr.Should().Contain("last row");

        // Negative or non-finite Quality metrics & non-positive ImageSize
        var negQuality = CreateValidPinholeBundle();
        negQuality.Quality.MeanError = -0.01;
        UndistortCore.TryValidatePinholeBundle(negQuality, out _).Should().BeFalse();

        var nanQuality = CreateValidPinholeBundle();
        nanQuality.Quality.MaxError = double.NaN;
        UndistortCore.TryValidatePinholeBundle(nanQuality, out _).Should().BeFalse();

        var badSize = CreateValidPinholeBundle();
        badSize.ImageSize = new CalibrationImageSizeV2 { Width = 0, Height = 480 };
        UndistortCore.TryValidatePinholeBundle(badSize, out _).Should().BeFalse();
    }

    [Fact]
    public void TryValidateInputImageSize_AndTryResolveCalibrationData_ShouldEnforceExactSizeAndPortPrecedence()
    {
        UndistortCore.TryValidateInputImageSize(640, 480, 640, 480, out _).Should().BeTrue();
        UndistortCore.TryValidateInputImageSize(640, 480, 320, 240, out var mismatchErr).Should().BeFalse();
        mismatchErr.Should().Contain("320x240").And.Contain("640x480");
        UndistortCore.TryValidateInputImageSize(640, 480, 0, 480, out _).Should().BeFalse();

        var opWithInline = CreateOperator(("CalibrationData", "{\"inline\":true}"));
        UndistortCore.TryResolveCalibrationData(
                opWithInline,
                new Dictionary<string, object> { ["CalibrationData"] = "{\"port\":true}" },
                out var fromPort,
                out _)
            .Should().BeTrue();
        fromPort.Should().Be("{\"port\":true}");

        UndistortCore.TryResolveCalibrationData(opWithInline, null, out var fromInline, out _).Should().BeTrue();
        fromInline.Should().Be("{\"inline\":true}");

        UndistortCore.TryResolveCalibrationData(CreateOperator(("CalibrationData", "   ")), null, out _, out var emptyErr)
            .Should().BeFalse();
        emptyErr.Should().Contain("Calibration data is required");
    }

    [Fact]
    public void BuildLutCacheKey_ShouldNormalizeJsonWhitespaceAndSignedZero_WhileDistinguishingTinyPerturbations()
    {
        var prettyJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: false, width: 640, height: 480);
        var compactWithExtraMetadataJson = """
            {"schemaVersion":2,"bundleId":"other-id","calibrationKind":"cameraIntrinsics","transformModel":"none","sourceFrame":"image","targetFrame":"imageUndistorted","imageSize":{"width":640,"height":480},"intrinsics":{"cameraMatrix":[[500.0,-0.0,320.0],[0.0,500.0,240.0],[0.0,0.0,1.0]]},"distortion":{"model":"brownConrady","coefficients":[0.1,0.01,-0.0,0.0,0.0]},"quality":{"accepted":true,"meanError":0.19,"maxError":0.31,"diagnostics":["extra-note"]}}
            """;

        UndistortCore.TryValidatePinholeCalibrationJson(prettyJson, out var bundleA, out var errA).Should().BeTrue(errA);
        UndistortCore.TryValidatePinholeCalibrationJson(compactWithExtraMetadataJson, out var bundleB, out var errB).Should().BeTrue(errB);

        var keyA = UndistortCore.BuildLutCacheKey(
            bundleA.Intrinsics!.CameraMatrix,
            bundleA.Distortion!.Coefficients,
            bundleA.ImageSize!.Width,
            bundleA.ImageSize.Height,
            bundleA.Distortion.Model);
        var keyB = UndistortCore.BuildLutCacheKey(
            bundleB.Intrinsics!.CameraMatrix,
            bundleB.Distortion!.Coefficients,
            bundleB.ImageSize!.Width,
            bundleB.ImageSize.Height,
            bundleB.Distortion.Model);

        keyB.Should().Be(keyA);

        // Micro-perturbations must never collide
        var perturbedK = CreateValidPinholeBundle();
        perturbedK.Intrinsics!.CameraMatrix[0][0] = 500.0 + 1e-12;
        var keyPerturbedK = UndistortCore.BuildLutCacheKey(
            perturbedK.Intrinsics.CameraMatrix,
            bundleA.Distortion.Coefficients,
            640,
            480,
            DistortionModelV2.BrownConrady);
        keyPerturbedK.Should().NotBe(keyA);

        var perturbedD = new[] { 0.1 + 1e-15, 0.01, 0.0, 0.0, 0.0 };
        var keyPerturbedD = UndistortCore.BuildLutCacheKey(
            bundleA.Intrinsics.CameraMatrix,
            perturbedD,
            640,
            480,
            DistortionModelV2.BrownConrady);
        keyPerturbedD.Should().NotBe(keyA);

        var keyDifferentSize = UndistortCore.BuildLutCacheKey(
            bundleA.Intrinsics.CameraMatrix,
            bundleA.Distortion.Coefficients,
            1280,
            960,
            DistortionModelV2.BrownConrady);
        keyDifferentSize.Should().NotBe(keyA);

        // DistortionModelV2.None normalizes empty and all-zero vectors to identical keys
        var keyNoneEmpty = UndistortCore.BuildLutCacheKey(bundleA.Intrinsics.CameraMatrix, [], 640, 480, DistortionModelV2.None);
        var keyNoneZeros = UndistortCore.BuildLutCacheKey(bundleA.Intrinsics.CameraMatrix, [0.0, 0.0, 0.0, 0.0, 0.0], 640, 480, DistortionModelV2.None);
        keyNoneZeros.Should().Be(keyNoneEmpty);
    }

    [Fact]
    public void UndistortImageContractProvider_ShouldCoverAll28StandardVariantsAndForbidMinMax()
    {
        var contracts = OperatorImageContractResolver.Resolve(typeof(UndistortOperator), OperatorType.Undistort);
        var contract = contracts.Should().ContainSingle().Subject;

        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NativeDepths.Should().Equal("CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F");
        contract.ImplicitConversionPolicy.Should().Be("None");
        contract.InputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.OutputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");

        contract.Variants.Should().HaveCount(28);

        var allDepths = new[] { "CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F" };
        var admittedDepths = new HashSet<string>(StringComparer.Ordinal) { "CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F" };
        var admittedChannels = new HashSet<int> { 1, 3, 4 };

        foreach (var depth in allDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                var variant = contract.Variants.Should()
                    .ContainSingle(v => v.Mode == "Default" && v.Depth == depth && v.Channels == ch)
                    .Subject;
                variant.ConversionPolicy.Should().Be("None");
                variant.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");

                if (admittedDepths.Contains(depth) && admittedChannels.Contains(ch))
                {
                    variant.Admission.Should().Be(ImageContractAdmission.Allowed);
                    variant.Verification.Should().Be(ImageContractVerification.VerifiedSupport);
                    variant.InputValuePolicy.Should().Be(
                        depth is "CV_32F" or "CV_64F"
                            ? ImageContractInputValuePolicy.RejectNonFinite
                            : ImageContractInputValuePolicy.Any);
                }
                else
                {
                    variant.Admission.Should().Be(ImageContractAdmission.Rejected);
                    variant.Verification.Should().Be(ImageContractVerification.VerifiedRejection);
                    variant.FailureCode.Should().Be(
                        admittedDepths.Contains(depth) && ch == 2
                            ? "IMAGE_CHANNELS_UNSUPPORTED"
                            : "IMAGE_DEPTH_UNSUPPORTED");
                }
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_PureManagedGuards_ShouldHandleCancellationInvalidParamsAndDisposedOperator()
    {
        var sut = new UndistortOperator(NullLogger<UndistortOperator>.Instance);

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            Func<Task> act = () => sut.ExecuteAsync(CreateOperator(), null, cts.Token);
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        var invalidParamResult = await sut.ExecuteAsync(CreateOperator(("LutCacheSize", "16.5")), null);
        invalidParamResult.IsSuccess.Should().BeFalse();
        invalidParamResult.ErrorMessage.Should().Contain("LutCacheSize");

        sut.Dispose();
        var afterDisposeResult = await sut.ExecuteAsync(CreateOperator(), null);
        afterDisposeResult.IsSuccess.Should().BeFalse();
        afterDisposeResult.ErrorMessage.Should().Contain(nameof(UndistortOperator));
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    private static CalibrationBundleV2 CreateValidPinholeBundle() => new()
    {
        SchemaVersion = 2,
        CalibrationKind = CalibrationKindV2.CameraIntrinsics,
        TransformModel = TransformModelV2.None,
        SourceFrame = "image",
        TargetFrame = "imageUndistorted",
        ImageSize = new CalibrationImageSizeV2 { Width = 640, Height = 480 },
        Intrinsics = new CalibrationIntrinsicsV2
        {
            CameraMatrix =
            [
                [500.0, 0.0, 320.0],
                [0.0, 500.0, 240.0],
                [0.0, 0.0, 1.0]
            ]
        },
        Distortion = new CalibrationDistortionV2
        {
            Model = DistortionModelV2.BrownConrady,
            Coefficients = [0.1, 0.01, 0.0, 0.0, 0.0]
        },
        Quality = new CalibrationQualityV2
        {
            Accepted = true,
            MeanError = 0.11,
            MaxError = 0.23,
            InlierCount = 24,
            TotalSampleCount = 24
        }
    };

    [Fact]
    public void BuildRuntimeMonitoringOutput_ShouldEmitAllTwelveMonitoringKeysWithoutNativeMatAllocation()
    {
        var bundle = CreateValidPinholeBundle();
        var assessment = IntrinsicsCalibrationRuntimeFactory.AssessRuntimeQuality(bundle);
        var output = UndistortCore.BuildRuntimeMonitoringOutput(assessment);

        output.Should().HaveCount(12);
        output["CalibrationMeanError"].Should().Be(0.11);
        output["CalibrationMaxError"].Should().Be(0.23);
        output["RuntimeQualityGatePassed"].Should().Be(true);
        output["RuntimeQualityGateStatus"].Should().Be("pass");
        output["RuntimeDriftRisk"].Should().Be("low");
        output["RuntimeQualityMonitoringMode"].Should().Be("heuristic-baseline-only");
        output.Should().ContainKeys(
            "RuntimeQualityGateSummary",
            "RuntimeQualitySignals",
            "RuntimeQualityMeanThresholdUsage",
            "RuntimeQualityMaxThresholdUsage",
            "RuntimeQualityWorstThresholdUsage",
            "RuntimeQualityGateThresholds");
    }

    [Fact]
    public void CalibrationSharedGuards_AndUndistortJsonPortAndNonFiniteContract_ShouldFailClosedCleanly()
    {
        // 1. UndistortImageContractProvider float variants must declare IMAGE_NONFINITE_INPUT
        var contract = OperatorImageContractResolver.Resolve(typeof(UndistortOperator), OperatorType.Undistort).Single();
        contract.Variants
            .Where(v => v.Admission == ImageContractAdmission.Allowed && v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v => v.FailureCode == "IMAGE_NONFINITE_INPUT");

        // 2. JsonElement string CalibrationData on input port must be accepted
        var json = CalibrationBundleV2Json.Serialize(CreateValidPinholeBundle());
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json));
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        var inputs = new Dictionary<string, object> { ["CalibrationData"] = doc.RootElement.Clone() };
        UndistortCore.TryResolveCalibrationData(op, inputs, out var resolved, out var err).Should().BeTrue(err);
        resolved.Should().Be(json);

        // 3. Shared calibration guards: null matrix, float overflow, NaN quality error, invalid Pose3D JSON
        CalibrationBundleV2Json.HasMatrix(null, 3, 3).Should().BeFalse();

        double[][] overflow4x4 =
        [
            [1e300, 0, 0, 0],
            [0, 1, 0, 0],
            [0, 0, 1, 0],
            [0, 0, 0, 1]
        ];
        CalibrationBundleV2PoseHelpers.TryToMatrix4x4(overflow4x4, out _, out var ovfErr).Should().BeFalse();
        ovfErr.Should().Contain("overflows");

        var nanBundle = CreateValidPinholeBundle();
        nanBundle.Quality.MeanError = double.NaN;
        var nanAssess = IntrinsicsCalibrationRuntimeFactory.AssessRuntimeQuality(nanBundle);
        nanAssess.GatePassed.Should().BeFalse();
        nanAssess.Status.Should().Be("fail");
        double.IsFinite(nanAssess.MeanThresholdUsage).Should().BeTrue();

        Pose3DSerialization.TryParsePose("[[1,0,0,0],[0,\"bad\",0,0],[0,0,1,0],[0,0,0,1]]", out _, out _).Should().BeFalse();
        Pose3DSerialization.TryParsePose("{\"rotation\":[1,0,0,0,1,0,0,0,\"x\"],\"translation\":[0,0,0]}", out _, out _).Should().BeFalse();
    }
}
