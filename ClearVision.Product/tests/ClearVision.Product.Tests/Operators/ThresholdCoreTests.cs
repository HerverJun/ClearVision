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
public sealed class ThresholdCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldPreserveVersion110_ContractProvider_GenerationDependencies_AndSingleUseOtsuRule()
    {
        var operatorClrType = typeof(ThresholdOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("全局阈值处理");
        meta.Version.Should().Be("1.1.0");
        meta.CategoryId.Should().Be(OperatorCategoryId.SegmentationAndRegion);
        meta.Keywords.Should().Contain("二值化");

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(ThresholdImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(ThresholdCore),
            typeof(ThresholdImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var parameterRules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        parameterRules.Should().ContainSingle();
        parameterRules[0].Parameter.Should().Be("UseOtsu");
        parameterRules[0].Deprecated.Should().BeTrue();
        parameterRules[0].ReasonCode.Should().Be("THRESHOLD_USE_OTSU_COMPATIBILITY_ALIAS");

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.Thresholding);
        metadata.Should().NotBeNull();
        metadata!.InputPorts.Select(p => p.Name).Should().Equal("Image");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("Image");
        metadata.Parameters.Select(p => p.Name).Should().Equal("Threshold", "MaxValue", "Type", "UseOtsu");
    }

    [Fact]
    public void ImageContractProvider_ShouldAlignWithPureManagedContractLayoutMatrix()
    {
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(ThresholdOperator),
            OperatorType.Thresholding);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");

        string[] modes = [ThresholdCore.ModeFixed, ThresholdCore.ModeOtsu, ThresholdCore.ModeTriangle];
        string[] depths =
        [
            ThresholdCore.DepthCv8U,
            ThresholdCore.DepthCv16U,
            ThresholdCore.DepthCv16S,
            ThresholdCore.DepthCv32F,
            ThresholdCore.DepthCv64F
        ];
        int[] channels = [1, 3, 4];

        foreach (var mode in modes)
        {
            foreach (var depth in depths)
            {
                foreach (var ch in channels)
                {
                    var variant = contract.Variants.Single(v =>
                        v.Mode == mode &&
                        v.Depth == depth &&
                        v.Channels == ch);
                    var managedAllowed = ThresholdCore.TryValidateContractLayout(
                        depth,
                        ch,
                        mode,
                        out var failureCode,
                        out _);

                    if (variant.Admission == ImageContractAdmission.Allowed)
                    {
                        managedAllowed.Should().BeTrue($"{mode} {depth}C{ch} should be allowed");
                        failureCode.Should().BeEmpty();
                    }
                    else
                    {
                        managedAllowed.Should().BeFalse($"{mode} {depth}C{ch} should be rejected");
                        failureCode.Should().Be(variant.FailureCode);
                    }
                }
            }
        }

        ThresholdCore.TryValidateContractLayout("CV_8U", 2, ThresholdCore.ModeFixed, out var badChCode, out _)
            .Should().BeFalse();
        badChCode.Should().Be(ThresholdCore.FailureCodeChannelsUnsupported);

        ThresholdCore.TryValidateContractLayout("CV_32S", 1, ThresholdCore.ModeFixed, out var badDepthCode, out _)
            .Should().BeFalse();
        badDepthCode.Should().Be(ThresholdCore.FailureCodeDepthUnsupported);
    }

    [Fact]
    public void TryResolveParameters_AndValidateParameters_ShouldAcceptAllSupportedTypeRepresentations_AndDeferFiniteNegativeThreshold()
    {
        var sut = new ThresholdOperator(NullLogger<ThresholdOperator>.Instance);

        var defaultOp = CreateOperator();
        ThresholdCore.TryResolveParameters(defaultOp, out var defaultSettings, out var defaultErr)
            .Should().BeTrue(defaultErr);
        defaultSettings.Threshold.Should().Be(127.0);
        defaultSettings.MaxValue.Should().Be(255.0);
        defaultSettings.BaseKind.Should().Be(ThresholdBaseKind.Binary);
        defaultSettings.AutoMode.Should().Be(ThresholdAutoMode.None);
        defaultSettings.ContractMode.Should().Be("Fixed");
        defaultSettings.EffectiveTypeCode.Should().Be(0);
        sut.ValidateParameters(defaultOp).IsValid.Should().BeTrue();

        foreach (var deferredThreshold in new[] { -10.0, -32768.0, -1e100, 1e100 })
        {
            var negOp = CreateOperator(("Threshold", deferredThreshold), ("MaxValue", -5.0));
            sut.ValidateParameters(negOp).IsValid.Should().BeTrue($"Threshold={deferredThreshold} must pass static validation");
        }

        (object RawType, bool UseOtsu, ThresholdBaseKind ExpectedBase, ThresholdAutoMode ExpectedAuto, int ExpectedEffective, string ExpectedMode)[] validCases =
        [
            (0, false, ThresholdBaseKind.Binary, ThresholdAutoMode.None, 0, "Fixed"),
            (1, false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.None, 1, "Fixed"),
            (2, false, ThresholdBaseKind.Trunc, ThresholdAutoMode.None, 2, "Fixed"),
            (3, false, ThresholdBaseKind.ToZero, ThresholdAutoMode.None, 3, "Fixed"),
            (4, false, ThresholdBaseKind.ToZeroInv, ThresholdAutoMode.None, 4, "Fixed"),
            (8, false, ThresholdBaseKind.Binary, ThresholdAutoMode.Otsu, 8, "Otsu"),
            (9, false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.Otsu, 9, "Otsu"),
            (16, false, ThresholdBaseKind.Binary, ThresholdAutoMode.Triangle, 16, "Triangle"),
            (17, false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.Triangle, 17, "Triangle"),
            ((byte)1, true, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.Otsu, 9, "Otsu"),
            (8L, false, ThresholdBaseKind.Binary, ThresholdAutoMode.Otsu, 8, "Otsu"),
            (16.0, false, ThresholdBaseKind.Binary, ThresholdAutoMode.Triangle, 16, "Triangle"),
            (2m, false, ThresholdBaseKind.Trunc, ThresholdAutoMode.None, 2, "Fixed"),
            ("0", false, ThresholdBaseKind.Binary, ThresholdAutoMode.None, 0, "Fixed"),
            ("8", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Otsu, 8, "Otsu"),
            ("16", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Triangle, 16, "Triangle"),
            ("0|Binary (正向二值化)", false, ThresholdBaseKind.Binary, ThresholdAutoMode.None, 0, "Fixed"),
            ("1|Binary Inv (反向二值化)", false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.None, 1, "Fixed"),
            ("2|Trunc (截断至阈值)", false, ThresholdBaseKind.Trunc, ThresholdAutoMode.None, 2, "Fixed"),
            ("3|To Zero (低于阈值归零)", false, ThresholdBaseKind.ToZero, ThresholdAutoMode.None, 3, "Fixed"),
            ("4|To Zero Inv (高于阈值归零)", false, ThresholdBaseKind.ToZeroInv, ThresholdAutoMode.None, 4, "Fixed"),
            ("8|Otsu (大津最大类间方差)", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Otsu, 8, "Otsu"),
            ("16|Triangle (三角法自动阈值)", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Triangle, 16, "Triangle"),
            ("Binary", false, ThresholdBaseKind.Binary, ThresholdAutoMode.None, 0, "Fixed"),
            ("binaryinv", false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.None, 1, "Fixed"),
            ("TRUNC", false, ThresholdBaseKind.Trunc, ThresholdAutoMode.None, 2, "Fixed"),
            ("ToZero", false, ThresholdBaseKind.ToZero, ThresholdAutoMode.None, 3, "Fixed"),
            ("tozeroinv", false, ThresholdBaseKind.ToZeroInv, ThresholdAutoMode.None, 4, "Fixed"),
            ("Otsu", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Otsu, 8, "Otsu"),
            ("TRIANGLE", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Triangle, 16, "Triangle"),
            ("Binary|Otsu", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Otsu, 8, "Otsu"),
            ("BinaryInv|Otsu", false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.Otsu, 9, "Otsu"),
            ("Binary|Triangle", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Triangle, 16, "Triangle"),
            ("BinaryInv|Triangle", false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.Triangle, 17, "Triangle"),
            ("Otsu|BinaryInv", false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.Otsu, 9, "Otsu"),
            ("0|8", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Otsu, 8, "Otsu"),
            ("1|8", false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.Otsu, 9, "Otsu"),
            ("0|16", false, ThresholdBaseKind.Binary, ThresholdAutoMode.Triangle, 16, "Triangle"),
            ("1|16", false, ThresholdBaseKind.BinaryInv, ThresholdAutoMode.Triangle, 17, "Triangle")
        ];

        foreach (var testCase in validCases)
        {
            var op = CreateOperator(("Type", testCase.RawType), ("UseOtsu", testCase.UseOtsu));
            ThresholdCore.TryResolveParameters(op, out var resolved, out var err)
                .Should().BeTrue($"Type={testCase.RawType}, UseOtsu={testCase.UseOtsu} should resolve: {err}");
            resolved.BaseKind.Should().Be(testCase.ExpectedBase);
            resolved.AutoMode.Should().Be(testCase.ExpectedAuto);
            resolved.EffectiveTypeCode.Should().Be(testCase.ExpectedEffective);
            resolved.ContractMode.Should().Be(testCase.ExpectedMode);
            sut.ValidateParameters(op).IsValid.Should().BeTrue();
        }
    }

    [Fact]
    public void ValidateParameters_ShouldRejectBooleans_Thousands_MalformedStrings_NonFinite_AndDuplicateParameters()
    {
        var sut = new ThresholdOperator(NullLogger<ThresholdOperator>.Instance);

        using var jsonDoc = JsonDocument.Parse("""
        {
            "boolTrue": true,
            "numOne": 1,
            "frac": 1.5,
            "strNum": "200.5",
            "strType": "BinaryInv",
            "obj": {}
        }
        """);

        object[] invalidSerializableDoubles =
        [
            true,
            false,
            "",
            "   ",
            "abc",
            "1,000",
            "127,5",
            "NaN",
            "Infinity",
            "-Infinity",
            "∞",
            "-∞",
            jsonDoc.RootElement.GetProperty("boolTrue"),
            jsonDoc.RootElement.GetProperty("obj")
        ];

        foreach (var badVal in invalidSerializableDoubles)
        {
            sut.ValidateParameters(CreateOperator(("Threshold", badVal))).IsValid
                .Should().BeFalse($"Threshold={badVal} must be rejected");
            sut.ValidateParameters(CreateOperator(("MaxValue", badVal))).IsValid
                .Should().BeFalse($"MaxValue={badVal} must be rejected");
        }

        // Direct raw CLR non-finite float/double and JsonElement checks (bypassing Parameter JSON serializer)
        foreach (object rawNonFinite in new object[]
                 {
                     double.NaN,
                     double.PositiveInfinity,
                     double.NegativeInfinity,
                     float.NaN,
                     float.PositiveInfinity,
                     float.NegativeInfinity,
                     true,
                     false,
                     jsonDoc.RootElement.GetProperty("boolTrue"),
                     jsonDoc.RootElement.GetProperty("obj")
                 })
        {
            ThresholdCore.TryParseRawDoubleValue(rawNonFinite, 127.0, out _).Should().BeFalse();
        }

        ThresholdCore.TryParseRawDoubleValue(jsonDoc.RootElement.GetProperty("strNum"), 127.0, out var parsedJsonDouble)
            .Should().BeTrue();
        parsedJsonDouble.Should().Be(200.5);

        ThresholdCore.TryParseRawTypeCode(jsonDoc.RootElement.GetProperty("strType"), out var parsedJsonType, out _)
            .Should().BeTrue();
        parsedJsonType.Should().Be(1);

        object[] invalidBools =
        [
            0,
            1,
            1.0,
            "",
            "   ",
            "0",
            "1",
            "yes",
            "no",
            jsonDoc.RootElement.GetProperty("numOne"),
            jsonDoc.RootElement.GetProperty("obj")
        ];

        foreach (var badBool in invalidBools)
        {
            sut.ValidateParameters(CreateOperator(("UseOtsu", badBool))).IsValid
                .Should().BeFalse($"UseOtsu={badBool} must be rejected");
            ThresholdCore.TryParseRawBoolValue(badBool, false, out _).Should().BeFalse();
        }

        object[] invalidTypes =
        [
            true,
            false,
            -1,
            5,
            6,
            7,
            99,
            1.5,
            1.5f,
            1.5m,
            "",
            "   ",
            "invalid",
            "1.5",
            "0.0",
            "1,000",
            "1,8",
            "99",
            "Binary|Invalid",
            "0|Garbage",
            "Binary|BinaryInv",
            "BinaryInv|Trunc",
            "1|2",
            "Otsu|Otsu",
            jsonDoc.RootElement.GetProperty("boolTrue"),
            jsonDoc.RootElement.GetProperty("frac"),
            jsonDoc.RootElement.GetProperty("obj")
        ];

        foreach (var badType in invalidTypes)
        {
            sut.ValidateParameters(CreateOperator(("Type", badType))).IsValid
                .Should().BeFalse($"Type={badType} must be rejected");
        }

        foreach (object rawNonFiniteType in new object[] { double.NaN, double.PositiveInfinity, float.NaN })
        {
            ThresholdCore.TryParseRawTypeCode(rawNonFiniteType, out _, out _).Should().BeFalse();
        }

        (string First, object FirstVal, string Second, object SecondVal)[] duplicatePairs =
        [
            ("Threshold", 100.0, "threshold", 120.0),
            ("MaxValue", 200.0, "MAXVALUE", 255.0),
            ("Type", 0, "type", 1),
            ("UseOtsu", false, "useotsu", true)
        ];

        foreach (var dup in duplicatePairs)
        {
            var dupOp = CreateOperator((dup.First, dup.FirstVal), (dup.Second, dup.SecondVal));
            ThresholdCore.TryResolveParameters(dupOp, out _, out var dupError).Should().BeFalse();
            dupError.Should().ContainEquivalentOf("Duplicate parameter");
            sut.ValidateParameters(dupOp).IsValid.Should().BeFalse();
        }
    }

    [Fact]
    public void ModeCombinations_ShouldPreserveExactLockedContractMessages()
    {
        var sut = new ThresholdOperator(NullLogger<ThresholdOperator>.Instance);

        foreach (object otsuAndTriangle in new object[] { 24, "24", "Otsu|Triangle", "8|16" })
        {
            var validation = sut.ValidateParameters(CreateOperator(("Type", otsuAndTriangle)));
            validation.IsValid.Should().BeFalse();
            validation.Errors.Should().Contain("Threshold type cannot combine Otsu and Triangle.");
        }

        foreach (object triangleType in new object[] { 16, "16", "Triangle", "16|Triangle (三角法自动阈值)", "BinaryInv|Triangle" })
        {
            var validation = sut.ValidateParameters(CreateOperator(("Type", triangleType), ("UseOtsu", true)));
            validation.IsValid.Should().BeFalse();
            validation.Errors.Should().Contain("UseOtsu cannot be combined with Triangle threshold type.");
        }

        (object TypeVal, bool UseOtsu)[] nonBinaryAutoCases =
        [
            (2 | 8, false),
            (3 | 16, false),
            ("Trunc|Otsu", false),
            ("ToZero|Triangle", false),
            ("ToZeroInv|Otsu", false),
            ("Trunc", true),
            ("ToZero", true),
            ("ToZeroInv", true)
        ];

        foreach (var invalidCombo in nonBinaryAutoCases)
        {
            var validation = sut.ValidateParameters(CreateOperator(("Type", invalidCombo.TypeVal), ("UseOtsu", invalidCombo.UseOtsu)));
            validation.IsValid.Should().BeFalse();
            validation.Errors.Should().Contain(e => e.Contains("Binary", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ParameterParsing_AndDynamicRangeDiagnostics_UnderDeDeAndTrTr_ShouldBeStrictlyInvariant()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var cultureName in new[] { "de-DE", "tr-TR" })
            {
                var culture = CultureInfo.GetCultureInfo(cultureName);
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;

                using var jsonDoc = JsonDocument.Parse("""
                {
                    "threshold": "-12.75",
                    "maxValue": "200.5",
                    "type": "binaryinv|otsu",
                    "useOtsu": "FALSE"
                }
                """);

                var op = CreateOperator(
                    ("Threshold", jsonDoc.RootElement.GetProperty("threshold")),
                    ("MaxValue", jsonDoc.RootElement.GetProperty("maxValue")),
                    ("Type", jsonDoc.RootElement.GetProperty("type")),
                    ("UseOtsu", jsonDoc.RootElement.GetProperty("useOtsu")));

                ThresholdCore.TryResolveParameters(op, out var resolved, out var err)
                    .Should().BeTrue($"{cultureName}: {err}");
                resolved.Threshold.Should().Be(-12.75);
                resolved.MaxValue.Should().Be(200.5);
                resolved.BaseKind.Should().Be(ThresholdBaseKind.BinaryInv);
                resolved.AutoMode.Should().Be(ThresholdAutoMode.Otsu);
                resolved.EffectiveTypeCode.Should().Be(9);

                ThresholdCore.TryResolveParameters(
                    CreateOperator(("Type", "TRIANGLE")), out var triResolved, out _)
                    .Should().BeTrue();
                triResolved.AutoMode.Should().Be(ThresholdAutoMode.Triangle);

                ThresholdCore.TryResolveParameters(
                    CreateOperator(("Threshold", "12,5")), out _, out _).Should().BeFalse();
                ThresholdCore.TryResolveParameters(
                    CreateOperator(("MaxValue", "1,000")), out _, out _).Should().BeFalse();

                ThresholdCore.TryValidateDynamicRange("CV_8U", "Fixed", -1.5, 255.0, out var diag)
                    .Should().BeFalse();
                diag.Should().Contain("Threshold=-1.5;");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void TryValidateDynamicRange_ShouldEnforceExactDepthBounds_AndFloat32OverflowGate()
    {
        ThresholdCore.TryValidateDynamicRange("CV_8U", "Fixed", 0.0, 255.0, out _).Should().BeTrue();
        ThresholdCore.TryValidateDynamicRange("CV_8U", "Fixed", -0.001, 255.0, out _).Should().BeFalse();
        ThresholdCore.TryValidateDynamicRange("CV_8U", "Otsu", 127.0, 256.0, out _).Should().BeFalse();

        ThresholdCore.TryValidateDynamicRange("CV_16U", "Otsu", 0.0, 65535.0, out _).Should().BeTrue();
        ThresholdCore.TryValidateDynamicRange("CV_16U", "Fixed", -1.0, 65535.0, out _).Should().BeFalse();
        ThresholdCore.TryValidateDynamicRange("CV_16U", "Fixed", 100.0, 65536.0, out _).Should().BeFalse();

        ThresholdCore.TryValidateDynamicRange("CV_16S", "Fixed", -32768.0, 32767.0, out _).Should().BeTrue();
        ThresholdCore.TryValidateDynamicRange("CV_16S", "Fixed", -32769.0, 100.0, out _).Should().BeFalse();
        ThresholdCore.TryValidateDynamicRange("CV_16S", "Fixed", 0.0, 32768.0, out _).Should().BeFalse();

        ThresholdCore.TryValidateDynamicRange("CV_32F", "Fixed", -float.MaxValue, float.MaxValue, out _).Should().BeTrue();
        ThresholdCore.TryValidateDynamicRange("CV_32F", "Fixed", 1e100, 1.0, out var f32ThreshDiag).Should().BeFalse();
        f32ThreshDiag.Should().Contain("AllowedDomain=[-3.4028235E+38,3.4028235E+38]");
        ThresholdCore.TryValidateDynamicRange("CV_32F", "Fixed", 0.5, -1e100, out _).Should().BeFalse();
        // Values just above float.MaxValue that round to Single.PositiveInfinity must also be blocked.
        ThresholdCore.TryValidateDynamicRange("CV_32F", "Fixed", 3.4028236e38, 1.0, out _).Should().BeFalse();

        ThresholdCore.TryValidateDynamicRange("CV_64F", "Fixed", -1e100, 1e100, out _).Should().BeTrue();
        ThresholdCore.TryValidateDynamicRange("CV_64F", "Fixed", -double.MaxValue, double.MaxValue, out _).Should().BeTrue();
        ThresholdCore.TryValidateDynamicRange("CV_64F", "Fixed", double.NaN, 1.0, out _).Should().BeFalse();
        ThresholdCore.TryValidateDynamicRange("CV_64F", "Fixed", 0.0, double.PositiveInfinity, out _).Should().BeFalse();
    }

    [Fact]
    public void CreateEvaluatorCompatibleOperatorOrSelf_ShouldPreserveCallerImmutability_AndNormalizeNonIntType()
    {
        var alreadyNative = CreateOperator(("Threshold", 100.0), ("Type", 8), ("UseOtsu", false));
        ThresholdCore.CreateEvaluatorCompatibleOperatorOrSelf(alreadyNative)
            .Should().BeSameAs(alreadyNative);

        var readableOp = CreateOperator(("Threshold", 64.0), ("Type", "BinaryInv|Otsu"), ("UseOtsu", "false"));
        var proxy = ThresholdCore.CreateEvaluatorCompatibleOperatorOrSelf(readableOp);
        proxy.Should().NotBeSameAs(readableOp);
        readableOp.Parameters.Single(p => p.Name == "Type").Value.Should().Be("BinaryInv|Otsu");
        Convert.ToInt32(proxy.Parameters.Single(p => p.Name == "Type").Value, CultureInfo.InvariantCulture)
            .Should().Be(9);
        proxy.Parameters.Single(p => p.Name == "UseOtsu").Value.Should().Be(false);

        var duplicateOp = CreateOperator(("Type", "Otsu"), ("type", "Binary"));
        ThresholdCore.CreateEvaluatorCompatibleOperatorOrSelf(duplicateOp)
            .Should().BeSameAs(duplicateOp);
    }

    [Fact]
    public void ManagedReferenceKernels_FixedModesAcrossAllFiveDepths_ShouldMatchOpenCvDefinitions()
    {
        byte[] sample8U = [40, 100, 180];
        ThresholdCore.TryApply8U(sample8U, MakeFixedSettings(100.0, 200.0, ThresholdBaseKind.Binary), out var r8Bin, out _).Should().BeTrue();
        r8Bin.Output.Should().Equal(0, 0, 200);
        ThresholdCore.TryApply8U(sample8U, MakeFixedSettings(100.0, 200.0, ThresholdBaseKind.BinaryInv), out var r8Inv, out _).Should().BeTrue();
        r8Inv.Output.Should().Equal(200, 200, 0);
        ThresholdCore.TryApply8U(sample8U, MakeFixedSettings(100.0, 200.0, ThresholdBaseKind.Trunc), out var r8Trunc, out _).Should().BeTrue();
        r8Trunc.Output.Should().Equal(40, 100, 100);
        ThresholdCore.TryApply8U(sample8U, MakeFixedSettings(100.0, 200.0, ThresholdBaseKind.ToZero), out var r8Tz, out _).Should().BeTrue();
        r8Tz.Output.Should().Equal(0, 0, 180);
        ThresholdCore.TryApply8U(sample8U, MakeFixedSettings(100.0, 200.0, ThresholdBaseKind.ToZeroInv), out var r8Tzi, out _).Should().BeTrue();
        r8Tzi.Output.Should().Equal(40, 100, 0);

        ushort[] sample16U = [500, 1000, 50000];
        ThresholdCore.TryApply16U(sample16U, MakeFixedSettings(1000.0, 60000.0, ThresholdBaseKind.Binary), out var r16UBin, out _).Should().BeTrue();
        r16UBin.Output.Should().Equal(0, 0, 60000);
        ThresholdCore.TryApply16U(sample16U, MakeFixedSettings(1000.0, 60000.0, ThresholdBaseKind.ToZeroInv), out var r16UTzi, out _).Should().BeTrue();
        r16UTzi.Output.Should().Equal(500, 1000, 0);

        short[] sample16S = [-500, -100, 250];
        ThresholdCore.TryApply16S(sample16S, MakeFixedSettings(-100.0, 10000.0, ThresholdBaseKind.Binary), out var r16SBin, out _).Should().BeTrue();
        r16SBin.Output.Should().Equal(0, 0, 10000);
        ThresholdCore.TryApply16S(sample16S, MakeFixedSettings(-100.0, 10000.0, ThresholdBaseKind.Trunc), out var r16STrunc, out _).Should().BeTrue();
        r16STrunc.Output.Should().Equal(-500, -100, -100);
        ThresholdCore.TryApply16S(sample16S, MakeFixedSettings(-100.0, 10000.0, ThresholdBaseKind.ToZero), out var r16STz, out _).Should().BeTrue();
        r16STz.Output.Should().Equal(0, 0, 250);

        float[] sample32F = [-0.5f, 0.25f, 0.75f];
        ThresholdCore.TryApply32F(sample32F, MakeFixedSettings(0.25, 1.5, ThresholdBaseKind.BinaryInv), out var r32Inv, out _).Should().BeTrue();
        r32Inv.Output.Should().Equal(1.5f, 1.5f, 0.0f);
        ThresholdCore.TryApply32F([0.1f, float.NaN], MakeFixedSettings(0.5, 1.0, ThresholdBaseKind.Binary), out _, out var f32NanErr).Should().BeFalse();
        f32NanErr.Should().StartWith(ThresholdCore.FailureCodeNonFiniteInput);
        ThresholdCore.TryApply32F(sample32F, MakeFixedSettings(1e100, 1.0, ThresholdBaseKind.Binary), out _, out var f32RangeErr).Should().BeFalse();
        f32RangeErr.Should().StartWith(ThresholdCore.FailureCodeDynamicRangeUndefined);

        double[] sample64F = [-1e50, 0.0, 1e50];
        ThresholdCore.TryApply64F(sample64F, MakeFixedSettings(0.0, 1e100, ThresholdBaseKind.Binary), out var r64Bin, out _).Should().BeTrue();
        r64Bin.Output.Should().Equal(0.0, 0.0, 1e100);
        ThresholdCore.TryApply64F([0.0, double.NegativeInfinity], MakeFixedSettings(0.0, 1.0, ThresholdBaseKind.Binary), out _, out var f64InfErr).Should().BeFalse();
        f64InfErr.Should().StartWith(ThresholdCore.FailureCodeNonFiniteInput);
    }

    [Fact]
    public async Task ManagedAutoThresholds_OutputMetadata_AndMissingOrDuplicateInputGuards_ShouldBehaveDeterministically()
    {
        byte[] bimodal8U = [20, 20, 25, 25, 210, 210, 220, 220];
        var otsu8 = ThresholdCore.ComputeOtsuThreshold8U(bimodal8U);
        otsu8.Should().BeInRange(25.0, 209.0);

        ushort[] bimodal16U = [400, 400, 450, 450, 42000, 42000, 43000, 43000];
        var otsu16 = ThresholdCore.ComputeOtsuThreshold16U(bimodal16U);
        otsu16.Should().BeInRange(450.0, 41999.0);

        var skewed8U = new byte[120];
        Array.Fill(skewed8U, (byte)15, 0, 90);
        for (var i = 0; i < 30; i++)
        {
            skewed8U[90 + i] = (byte)(20 + (i * 6));
        }

        var triangle8 = ThresholdCore.ComputeTriangleThreshold8U(skewed8U);
        triangle8.Should().BeInRange(15.0, 190.0);

        ThresholdCore.ComputeOtsuThreshold8U([77, 77, 77, 77]).Should().Be(0.0);
        double.IsFinite(ThresholdCore.ComputeTriangleThreshold8U([77, 77, 77, 77])).Should().BeTrue();

        var fixedMeta = ThresholdCore.BuildOutputMetadata(100.0, "CV_8UC3", "CV_8UC1", 3, isOtsu: false);
        fixedMeta["ActualThreshold"].Should().Be(100.0);
        fixedMeta["ColorConversion"].Should().Be("BGR_TO_GRAY");
        fixedMeta["OutputDepthPolicy"].Should().Be("PreserveAdmittedGrayDepth");
        fixedMeta.Should().NotContainKey("OtsuThreshold");

        var otsuMeta = ThresholdCore.BuildOutputMetadata(128.0, "CV_16UC4", "CV_16UC1", 4, isOtsu: true);
        otsuMeta["ColorConversion"].Should().Be("BGRA_TO_GRAY");
        otsuMeta["OtsuThreshold"].Should().Be(128.0);

        var sut = new ThresholdOperator(NullLogger<ThresholdOperator>.Instance);
        var noInputResult = await sut.ExecuteAsync(CreateOperator(), inputs: null);
        noInputResult.IsSuccess.Should().BeFalse();
        noInputResult.ErrorMessage.Should().Contain("No input image provided");

        var dupInputResult = await sut.ExecuteAsync(
            CreateOperator(),
            new Dictionary<string, object>
            {
                ["Image"] = "not-an-image-1",
                ["image"] = "not-an-image-2"
            });
        dupInputResult.IsSuccess.Should().BeFalse();
        dupInputResult.ErrorMessage.Should().Contain("Ambiguous duplicate input image keys");
    }

    [Fact]
    public void RuntimeContractEvaluator_TryResolveThresholdType_ShouldMatchThresholdCoreForPipeLabelsAndWhitespaceNames()
    {
        var pipeOtsuOp = CreateOperator(("Type", "8|Otsu (大津最大类间方差)"));
        ThresholdCore.ValidateParameters(pipeOtsuOp).IsValid.Should().BeTrue();
        ImageInputRuntimeContractEvaluator.TryResolveThresholdType(
                pipeOtsuOp,
                out var pipeType,
                out var pipeMode,
                out var pipeErr)
            .Should().BeTrue(pipeErr);
        pipeMode.Should().Be("Otsu");
        ((int)pipeType).Should().Be((int)OpenCvSharp.ThresholdTypes.Otsu);

        var namedBinaryInvOp = CreateOperator(("Type", "BinaryInv"));
        ImageInputRuntimeContractEvaluator.TryResolveThresholdType(
                namedBinaryInvOp,
                out var invType,
                out var invMode,
                out var invErr)
            .Should().BeTrue(invErr);
        invMode.Should().Be("Fixed");
        ((int)invType).Should().Be((int)OpenCvSharp.ThresholdTypes.BinaryInv);

        var trimmedNameOp = CreateOperator((" Type ", 8));
        ImageInputRuntimeContractEvaluator.TryResolveThresholdType(
                trimmedNameOp,
                out _,
                out var trimmedMode,
                out var trimmedErr)
            .Should().BeTrue(trimmedErr);
        trimmedMode.Should().Be("Otsu");
    }

    private static ThresholdSettings MakeFixedSettings(double threshold, double maxValue, ThresholdBaseKind baseKind) =>
        new(
            threshold,
            maxValue,
            baseKind,
            ThresholdAutoMode.None,
            UseOtsu: false,
            ExplicitTypeCode: (int)baseKind,
            EffectiveTypeCode: (int)baseKind,
            ThresholdCore.GetCanonicalBaseKindName(baseKind),
            ThresholdCore.ModeFixed);

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("ThresholdCoreTest", OperatorType.Thresholding, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(
                Guid.NewGuid(),
                name,
                name,
                string.Empty,
                "object",
                value,
                isRequired: false));
        }

        return op;
    }
}
