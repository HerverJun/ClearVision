using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class ColorConversionCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110_GenerationDependencies_SingleCnfParameterRules_AndImageContract()
    {
        var operatorClrType = typeof(ColorConversionOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(ColorConversionImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(ColorConversionCore),
            typeof(ColorConversionImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        // 单参数最多声明 1 条 CNF [OperatorParameterRule]
        var rules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(2);
        rules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);

        var rulesByParam = rules.ToDictionary(r => r.Parameter, StringComparer.OrdinalIgnoreCase);
        rulesByParam["ConversionCode"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Required);
        rulesByParam["ConversionCode"].ReasonCode.Should().Be(ColorConversionCore.ConversionCodeRequiredReasonCode);
        rulesByParam["SourceChannels"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        rulesByParam["SourceChannels"].ReasonCode.Should().Be(ColorConversionCore.SourceChannelsOptionalReasonCode);

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.ColorConversion);
        metadata.Should().NotBeNull();
        metadata!.InputPorts.Select(p => p.Name).Should().Equal("Image");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("Image");

        var paramsByName = metadata.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        paramsByName["ConversionCode"].DefaultValue.Should().Be(ColorConversionCore.DefaultConversionCode);
        paramsByName["ConversionCode"].Options.Should().NotBeNull();
        paramsByName["ConversionCode"].Options!.Select(o => o.Value)
            .Should().Equal(ColorConversionCore.AllSpecs.Select(s => s.CanonicalCode));
        paramsByName["SourceChannels"].DefaultValue.Should().Be(ColorConversionCore.DefaultSourceChannels);
        paramsByName["SourceChannels"].MinValue.Should().Be(ColorConversionCore.MinSourceChannels);
        paramsByName["SourceChannels"].MaxValue.Should().Be(ColorConversionCore.MaxSourceChannels);
    }

    [Fact]
    public void ImageContractProvider_ShouldCoverAll28ExactDefaultVariants_ZeroUnknown_AndNoMinMaxPolicy()
    {
        var contracts = OperatorImageContractResolver.Resolve(
            typeof(ColorConversionOperator),
            OperatorType.ColorConversion);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NativeDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");

        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().OnlyContain(v => v.Mode == "Default");
        contract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedSupport);
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == ColorConversionCore.FailureCodeNonFiniteInput);

        var twoChannelRejected = contract.Variants.Where(v =>
            v.Depth is "CV_8U" or "CV_16U" or "CV_32F" && v.Channels == 2).ToArray();
        twoChannelRejected.Should().HaveCount(3);
        twoChannelRejected.Should().OnlyContain(v =>
            v.Admission == ImageContractAdmission.Rejected &&
            v.Verification == ImageContractVerification.VerifiedRejection &&
            v.FailureCode == ColorConversionCore.FailureCodeChannelsUnsupported);

        var unsupportedDepthRejected = contract.Variants.Where(v =>
            v.Depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F").ToArray();
        unsupportedDepthRejected.Should().HaveCount(16);
        unsupportedDepthRejected.Should().OnlyContain(v =>
            v.Admission == ImageContractAdmission.Rejected &&
            v.Verification == ImageContractVerification.VerifiedRejection &&
            v.FailureCode == ColorConversionCore.FailureCodeDepthUnsupported);
    }

    [Fact]
    public void TryResolveConversionSpec_ShouldResolveAll20Specs_CaseInsensitive_Whitespace_AndOptionPipe_UnderDeDeAndTrTr()
    {
        ColorConversionCore.AllSpecs.Should().HaveCount(20);
        ColorConversionCore.AllSpecs.Count(s => s.SupportsCv16U).Should().Be(14);
        ColorConversionCore.AllSpecs.Count(s => !s.SupportsCv16U).Should().Be(6);

        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var cultureName in new[] { "tr-TR", "de-DE" })
            {
                var culture = CultureInfo.GetCultureInfo(cultureName);
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;

                foreach (var expected in ColorConversionCore.AllSpecs)
                {
                    string[] variants =
                    [
                        expected.CanonicalCode,
                        expected.CanonicalCode.ToLowerInvariant(),
                        expected.CanonicalCode.ToUpperInvariant(),
                        $"  {expected.CanonicalCode.ToLowerInvariant()}  ",
                        $"{expected.CanonicalCode}|{expected.DisplayLabel}",
                        $"  {expected.CanonicalCode.ToUpperInvariant()} | {expected.DisplayLabel}  "
                    ];

                    foreach (var raw in variants)
                    {
                        ColorConversionCore.TryResolveConversionSpec(raw, out var spec)
                            .Should().BeTrue($"{cultureName} should resolve '{raw}'");
                        spec.Should().Be(expected);

                        ColorConversionOperator.TryResolveConversionCode(raw, out var opCode, out var opCanonical)
                            .Should().BeTrue();
                        opCode.Should().Be(expected.OpenCvCode);
                        opCanonical.Should().Be(expected.CanonicalCode);

                        ColorConversionOperator.TryResolveConversionSpec(raw, out var specCode, out var reqCh, out var specCanonical)
                            .Should().BeTrue();
                        specCode.Should().Be(expected.OpenCvCode);
                        reqCh.Should().Be(expected.RequiredSourceChannels);
                        specCanonical.Should().Be(expected.CanonicalCode);
                    }
                }
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void ValidateParameters_ShouldRejectNumericBoolBlankMalformedPipeAndUnknownConversionCodes()
    {
        var sut = new ColorConversionOperator(NullLogger<ColorConversionOperator>.Instance);

        using var jsonDoc = JsonDocument.Parse("""
        {
            "numInt": 6,
            "numFloat": 6.5,
            "boolTrue": true,
            "boolFalse": false,
            "numStr": "6",
            "negStr": "-1",
            "zeroStr": "0",
            "obj": {}
        }
        """);

        object[] invalidCodes =
        [
            "",
            "   ",
            "0",
            "6",
            "-1",
            "1.5",
            "NaN",
            "Infinity",
            "-Infinity",
            "true",
            "false",
            "BGR2CMYK",
            "UNKNOWN2FOO",
            "|BGR2GRAY",
            "BGR2Lab|",
            "BGR2Lab|   ",
            "BGR2Lab|BGR转Lab|Extra",
            0,
            6,
            -1,
            6L,
            0.0,
            6.5,
            true,
            false,
            ColorConversionCodes.BGR2Lab,
            jsonDoc.RootElement.GetProperty("numInt"),
            jsonDoc.RootElement.GetProperty("numFloat"),
            jsonDoc.RootElement.GetProperty("boolTrue"),
            jsonDoc.RootElement.GetProperty("boolFalse"),
            jsonDoc.RootElement.GetProperty("numStr"),
            jsonDoc.RootElement.GetProperty("negStr"),
            jsonDoc.RootElement.GetProperty("zeroStr"),
            jsonDoc.RootElement.GetProperty("obj")
        ];

        foreach (var badCode in invalidCodes)
        {
            var op = CreateOperator(("ConversionCode", badCode, "enum"));
            ColorConversionCore.TryParseParameters(op, out _, out var coreError)
                .Should().BeFalse($"ConversionCode={badCode} must fail closed");
            coreError.Should().Contain("不支持的颜色转换代码");

            var validation = sut.ValidateParameters(op);
            validation.IsValid.Should().BeFalse($"ValidateParameters should reject ConversionCode={badCode}");
            validation.Errors.Should().Contain(msg => msg.Contains("不支持的颜色转换代码"));
        }
    }

    [Fact]
    public void ValidateParameters_ShouldStrictlyValidateSourceChannels_WithoutCouplingToRequiredSourceChannels()
    {
        var sut = new ColorConversionOperator(NullLogger<ColorConversionOperator>.Instance);

        using var jsonDoc = JsonDocument.Parse("""
        {
            "valid1": 1,
            "valid3Float": 3.0,
            "valid4Str": "4",
            "bad2": 2,
            "badFrac": 3.5,
            "badBool": true,
            "badThousands": "1,003",
            "badCommaDecimal": "3,0"
        }
        """);

        object[] invalidChannels =
        [
            -3, -1, 0, 2, 5, 8,
            1.5, 3.25f, 4.1m,
            "0", "2", "-1", "5", "3.5", "1,000", "3,0", "3,5",
            "NaN", "Infinity", "-Infinity", "∞", "-∞", "", "   ", "three",
            true, false,
            jsonDoc.RootElement.GetProperty("bad2"),
            jsonDoc.RootElement.GetProperty("badFrac"),
            jsonDoc.RootElement.GetProperty("badBool"),
            jsonDoc.RootElement.GetProperty("badThousands"),
            jsonDoc.RootElement.GetProperty("badCommaDecimal")
        ];

        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            foreach (var badCh in invalidChannels)
            {
                var op = CreateOperator(("SourceChannels", badCh, "int"));
                ColorConversionCore.TryParseParameters(op, out _, out var error)
                    .Should().BeFalse($"SourceChannels={badCh} must fail closed");
                error.Should().Contain("源通道数必须是1、3或4");
                sut.ValidateParameters(op).IsValid.Should().BeFalse();
            }

            object[] validChannels =
            [
                1, 3, 4, (short)1, (byte)3, 4L, 1.0, 3.0f, 4m,
                "1", "3", "4", " 3 ", "4.0",
                jsonDoc.RootElement.GetProperty("valid1"),
                jsonDoc.RootElement.GetProperty("valid3Float"),
                jsonDoc.RootElement.GetProperty("valid4Str")
            ];

            foreach (var goodCh in validChannels)
            {
                var op = CreateOperator(("SourceChannels", goodCh, "int"));
                ColorConversionCore.TryParseParameters(op, out var parsed, out var error)
                    .Should().BeTrue($"SourceChannels={goodCh} should succeed: {error}");
                parsed.ConfiguredSourceChannels.Should().BeOneOf(1, 3, 4);
                sut.ValidateParameters(op).IsValid.Should().BeTrue();
            }

            // 保持向后兼容契约：静态 ValidateParameters 不强制要求 SourceChannels == spec.RequiredSourceChannels
            var grayToBgrWithDefault3 = CreateOperator(
                ("ConversionCode", "GRAY2BGR", "enum"),
                ("SourceChannels", 3, "int"));
            sut.ValidateParameters(grayToBgrWithDefault3).IsValid.Should().BeTrue();

            var bgraToBgrWithDefault3 = CreateOperator(
                ("ConversionCode", "BGRA2BGR", "enum"),
                ("SourceChannels", 3, "int"));
            sut.ValidateParameters(bgraToBgrWithDefault3).IsValid.Should().BeTrue();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public async Task ExecuteCoreAsync_WithInvalidParameters_ShouldFailBeforeDecodingUnencodedImageWrapper()
    {
        var sut = new ColorConversionOperator(NullLogger<ColorConversionOperator>.Instance);
        var executeCore = typeof(ColorConversionOperator).GetMethod(
            "ExecuteCoreAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        using var dummyImage = new ImageWrapper(new byte[] { 1, 2, 3 });

        var invalidCases = new (Operator Op, string ExpectedSubstring)[]
        {
            (CreateOperator(("ConversionCode", "UNKNOWN2FOO", "enum")), "UNKNOWN2FOO"),
            (CreateOperator(("ConversionCode", 6, "enum")), "不支持的颜色转换代码"),
            (CreateOperator(("ConversionCode", true, "enum")), "不支持的颜色转换代码"),
            (CreateOperator(("SourceChannels", 2, "int")), "源通道数必须是1、3或4"),
            (CreateOperator(("SourceChannels", "3.5", "int")), "源通道数必须是1、3或4")
        };

        foreach (var (op, expectedSubstring) in invalidCases)
        {
            var task = (Task<OperatorExecutionOutput>)executeCore.Invoke(
                sut,
                [op, new Dictionary<string, object> { ["Image"] = dummyImage }, CancellationToken.None])!;
            var result = await task;
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain(expectedSubstring);
        }
    }

    [Fact]
    public void TryValidateImageInput_ShouldEnforceExactDepthAndChannelAdmissionMatrixForAll20Specs()
    {
        string[] allDepths = ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];
        int[] testChannels = [1, 2, 3, 4, 5];

        foreach (var spec in ColorConversionCore.AllSpecs)
        {
            var declaredDepths = ColorConversionCore.GetSupportedDepths(spec);
            if (spec.Family is ColorConversionSpaceFamily.Hsv or ColorConversionSpaceFamily.CieLab or ColorConversionSpaceFamily.Hls)
            {
                declaredDepths.Should().Equal("CV_8U", "CV_32F");
            }
            else
            {
                declaredDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
            }

            foreach (var depth in allDepths)
            {
                foreach (var ch in testChannels)
                {
                    var ok = ColorConversionCore.TryValidateImageInput(spec, depth, ch, out var code, out var err);

                    if (depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F")
                    {
                        ok.Should().BeFalse($"{spec.CanonicalCode} must reject {depth}C{ch}");
                        code.Should().Be(ColorConversionCore.FailureCodeDepthUnsupported);
                        err.Should().Contain(ColorConversionCore.FailureCodeDepthUnsupported);
                    }
                    else if (ch is 2 or 5)
                    {
                        ok.Should().BeFalse($"{spec.CanonicalCode} must reject unsupported layout {depth}C{ch}");
                        code.Should().Be(ColorConversionCore.FailureCodeChannelsUnsupported);
                        err.Should().Contain(ColorConversionCore.FailureCodeChannelsUnsupported);
                    }
                    else if (ch != spec.RequiredSourceChannels)
                    {
                        ok.Should().BeFalse($"{spec.CanonicalCode} requires C{spec.RequiredSourceChannels}, got C{ch}");
                        code.Should().Be(ColorConversionCore.FailureCodeChannelMismatch);
                        err.Should().Contain($"{spec.RequiredSourceChannels}");
                        err.Should().Contain($"{ch}");
                    }
                    else if (depth == "CV_16U" && !spec.SupportsCv16U)
                    {
                        ok.Should().BeFalse($"{spec.CanonicalCode} must reject CV_16U");
                        code.Should().Be(ColorConversionCore.FailureCodeModeDepthUnsupported);
                        err.Should().Contain(ColorConversionCore.FailureCodeModeDepthUnsupported);
                    }
                    else
                    {
                        ok.Should().BeTrue($"{spec.CanonicalCode} should admit {depth}C{ch}, but got: {err}");
                        code.Should().BeEmpty();
                        err.Should().BeEmpty();
                    }
                }
            }
        }
    }

    [Fact]
    public void ManagedColorConversion_Byte_ShouldMatchOpenCvAnalyticalGroundTruth_AcrossAll20Modes()
    {
        byte[] bgrPixel = [40, 120, 200];
        byte[] bgraPixel = [40, 120, 200, 128];
        byte[] rgbaPixel = [200, 120, 40, 128];
        byte[] grayPixel = [135];

        RunByte("BGR2GRAY", bgrPixel, 3).Should().Equal(135);
        RunByte("BGRA2GRAY", bgraPixel, 4).Should().Equal(135);
        RunByte("RGBA2GRAY", rgbaPixel, 4).Should().Equal(135);
        RunByte("GRAY2BGR", grayPixel, 1).Should().Equal(135, 135, 135);

        RunByte("BGRA2BGR", bgraPixel, 4).Should().Equal(40, 120, 200);
        RunByte("RGBA2BGR", rgbaPixel, 4).Should().Equal(40, 120, 200);
        RunByte("BGR2BGRA", bgrPixel, 3).Should().Equal(40, 120, 200, 255);
        RunByte("BGR2RGBA", bgrPixel, 3).Should().Equal(200, 120, 40, 255);
        RunByte("BGR2RGB", bgrPixel, 3).Should().Equal(200, 120, 40);
        RunByte("RGB2BGR", [200, 120, 40], 3).Should().Equal(40, 120, 200);

        var yuv = RunByte("BGR2YUV", bgrPixel, 3);
        yuv.Should().Equal(135, 81, 185);
        var bgrFromYuv = RunByte("YUV2BGR", yuv, 3);
        AssertByteTripletClose(bgrFromYuv, bgrPixel, maxDiff: 2);

        var xyz = RunByte("BGR2XYZ", bgrPixel, 3);
        xyz.Should().Equal(133, 131, 56);
        var bgrFromXyz = RunByte("XYZ2BGR", xyz, 3);
        AssertByteTripletClose(bgrFromXyz, bgrPixel, maxDiff: 3);

        var hsv = RunByte("BGR2HSV", bgrPixel, 3);
        hsv.Should().Equal(15, 204, 200);
        var bgrFromHsv = RunByte("HSV2BGR", hsv, 3);
        AssertByteTripletClose(bgrFromHsv, bgrPixel, maxDiff: 2);

        var hls = RunByte("BGR2HLS", bgrPixel, 3);
        hls.Should().Equal(15, 120, 170);
        var bgrFromHls = RunByte("HLS2BGR", hls, 3);
        AssertByteTripletClose(bgrFromHls, bgrPixel, maxDiff: 2);

        var lab = RunByte("BGR2Lab", bgrPixel, 3);
        lab.Should().Equal(148, 153, 182);
        var bgrFromLab = RunByte("Lab2BGR", lab, 3);
        AssertByteTripletClose(bgrFromLab, bgrPixel, maxDiff: 3);
    }

    [Fact]
    public void ManagedColorConversion_UInt16_ShouldPreserveFull16BitPrecision_AndRejectPerceptualSpaces()
    {
        ushort[] bgr16 = [10000, 30000, 50000];
        ushort[] bgr16Adjacent = [10000, 30008, 50000];

        var grayA = RunUInt16("BGR2GRAY", bgr16, 3);
        var grayB = RunUInt16("BGR2GRAY", bgr16Adjacent, 3);
        grayA.Should().Equal(33701);
        grayB[0].Should().BeGreaterThan(grayA[0], "16-bit grayscale conversion must preserve sub-8-bit LSB differences");

        RunUInt16("GRAY2BGR", [42123], 1).Should().Equal(42123, 42123, 42123);
        RunUInt16("BGR2BGRA", bgr16, 3).Should().Equal(10000, 30000, 50000, 65535);
        RunUInt16("BGR2RGBA", bgr16, 3).Should().Equal(50000, 30000, 10000, 65535);
        RunUInt16("BGRA2BGR", [10000, 30000, 50000, 12345], 4).Should().Equal(10000, 30000, 50000);
        RunUInt16("RGBA2BGR", [50000, 30000, 10000, 12345], 4).Should().Equal(10000, 30000, 50000);
        RunUInt16("BGRA2GRAY", [10000, 30000, 50000, 12345], 4).Should().Equal(33701);
        RunUInt16("RGBA2GRAY", [50000, 30000, 10000, 12345], 4).Should().Equal(33701);
        RunUInt16("BGR2RGB", bgr16, 3).Should().Equal(50000, 30000, 10000);
        RunUInt16("RGB2BGR", [50000, 30000, 10000], 3).Should().Equal(10000, 30000, 50000);

        var yuv16 = RunUInt16("BGR2YUV", bgr16, 3);
        var bgrFromYuv16 = RunUInt16("YUV2BGR", yuv16, 3);
        for (var c = 0; c < 3; c++)
        {
            Math.Abs(bgrFromYuv16[c] - bgr16[c]).Should().BeLessThanOrEqualTo(32);
        }

        var xyz16 = RunUInt16("BGR2XYZ", bgr16, 3);
        var bgrFromXyz16 = RunUInt16("XYZ2BGR", xyz16, 3);
        for (var c = 0; c < 3; c++)
        {
            Math.Abs(bgrFromXyz16[c] - bgr16[c]).Should().BeLessThanOrEqualTo(8);
        }

        string[] perceptualCodes = ["BGR2HSV", "HSV2BGR", "BGR2Lab", "Lab2BGR", "BGR2HLS", "HLS2BGR"];
        foreach (var code in perceptualCodes)
        {
            ColorConversionCore.TryResolveConversionSpec(code, out var spec).Should().BeTrue();
            var ok = ColorConversionCore.TryConvertBufferUInt16(bgr16, 1, 1, 3, spec, out _, out var failureCode, out var error);
            ok.Should().BeFalse($"{code} must reject CV_16U");
            failureCode.Should().Be(ColorConversionCore.FailureCodeModeDepthUnsupported);
            error.Should().Contain(ColorConversionCore.FailureCodeModeDepthUnsupported);
        }
    }

    [Fact]
    public void ManagedColorConversion_Float32_ShouldRoundTripAllSpaces_AndRejectNonFiniteInputs()
    {
        float[] bgr32 = [0.2f, 0.5f, 0.8f];

        var gray = RunFloat32("BGR2GRAY", bgr32, 3);
        gray[0].Should().BeApproximately(0.5555f, 1e-5f);
        RunFloat32("GRAY2BGR", gray, 1).Should().Equal(gray[0], gray[0], gray[0]);
        RunFloat32("BGR2BGRA", bgr32, 3).Should().Equal(0.2f, 0.5f, 0.8f, 1.0f);
        RunFloat32("BGR2RGBA", bgr32, 3).Should().Equal(0.8f, 0.5f, 0.2f, 1.0f);

        (string Forward, string Inverse, float Tolerance)[] roundTripPairs =
        [
            ("BGR2RGB", "RGB2BGR", 1e-6f),
            ("BGR2YUV", "YUV2BGR", 1e-3f),
            ("BGR2XYZ", "XYZ2BGR", 1e-5f),
            ("BGR2HSV", "HSV2BGR", 1e-5f),
            ("BGR2HLS", "HLS2BGR", 1e-5f),
            ("BGR2Lab", "Lab2BGR", 1e-3f)
        ];

        foreach (var (forward, inverse, tol) in roundTripPairs)
        {
            var mid = RunFloat32(forward, bgr32, 3);
            var restored = RunFloat32(inverse, mid, 3);
            for (var c = 0; c < 3; c++)
            {
                restored[c].Should().BeApproximately(bgr32[c], tol, $"{forward} -> {inverse} channel {c}");
            }
        }

        ColorConversionCore.TryResolveConversionSpec("BGR2Lab", out var labSpec).Should().BeTrue();
        foreach (var nonFinite in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            float[] badInput = [0.2f, nonFinite, 0.8f];
            var ok = ColorConversionCore.TryConvertBufferFloat32(badInput, 1, 1, 3, labSpec, out _, out var failureCode, out var error);
            ok.Should().BeFalse();
            failureCode.Should().Be(ColorConversionCore.FailureCodeNonFiniteInput);
            error.Should().Contain(ColorConversionCore.FailureCodeNonFiniteInput);
        }
    }

    private static byte[] RunByte(string code, byte[] src, int channels)
    {
        ColorConversionCore.TryResolveConversionSpec(code, out var spec).Should().BeTrue();
        ColorConversionCore.TryConvertBufferByte(src, 1, 1, channels, spec, out var dst, out _, out var error)
            .Should().BeTrue(error);
        return dst;
    }

    private static ushort[] RunUInt16(string code, ushort[] src, int channels)
    {
        ColorConversionCore.TryResolveConversionSpec(code, out var spec).Should().BeTrue();
        ColorConversionCore.TryConvertBufferUInt16(src, 1, 1, channels, spec, out var dst, out _, out var error)
            .Should().BeTrue(error);
        return dst;
    }

    private static float[] RunFloat32(string code, float[] src, int channels)
    {
        ColorConversionCore.TryResolveConversionSpec(code, out var spec).Should().BeTrue();
        ColorConversionCore.TryConvertBufferFloat32(src, 1, 1, channels, spec, out var dst, out _, out var error)
            .Should().BeTrue(error);
        return dst;
    }

    private static void AssertByteTripletClose(byte[] actual, byte[] expected, int maxDiff)
    {
        actual.Should().HaveCount(3);
        for (var i = 0; i < 3; i++)
        {
            Math.Abs(actual[i] - expected[i]).Should().BeLessThanOrEqualTo(maxDiff);
        }
    }

    [Fact]
    public void TryParseParameters_WithDuplicateCaseConflictingParameters_ShouldFailClosed()
    {
        var op = CreateOperator(
            ("ConversionCode", "BGR2GRAY", "enum"),
            ("conversioncode", "BGR2HSV", "enum"));

        ColorConversionCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("Duplicate");
    }

    private static Operator CreateOperator(params (string Name, object? Value, string DataType)[] parameters)
    {
        var op = new Operator("ColorConversionTest", OperatorType.ColorConversion, 0, 0);
        foreach (var (name, value, dataType) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, dataType, value));
        }

        return op;
    }
}
