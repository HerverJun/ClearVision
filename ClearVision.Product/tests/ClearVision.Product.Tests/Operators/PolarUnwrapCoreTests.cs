using System.Collections;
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
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(
    TestDomain.Core,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "operator-quality")]
public sealed class PolarUnwrapCoreTests
{
    private sealed record CustomCenterDto(double X, double Y);

    [Fact]
    public void OperatorAttributes_ShouldDeclareImageContractGenerationDependenciesAndSingleRulePerParameter()
    {
        var operatorType = typeof(PolarUnwrapOperator);

        var contractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(PolarUnwrapImageContractProvider));

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(PolarUnwrapCore));
        dependencies.Should().Contain(typeof(PolarUnwrapImageContractProvider));
        dependencies.Should().Contain(typeof(ImageContractVariantFactory));

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(2);
        rules.Select(r => r.Parameter.ToLowerInvariant()).Should().OnlyHaveUniqueItems();

        foreach (var paramName in new[] { "CenterX", "CenterY" })
        {
            var rule = rules.Single(r => r.Parameter == paramName);
            rule.SatisfiedByInputPorts.Should().Equal("Center");
            rule.ReasonCode.Should().Be(PolarUnwrapCore.CenterFallbackRuleReasonCode);
        }
    }

    [Fact]
    public void ImageContractProvider_ShouldCoverAll28StandardVariantsWithZeroUnknownAndNoMinMaxKeyword()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.PolarUnwrap)!;
        var contract = metadata.ImageInputContracts.Should().ContainSingle().Subject;

        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(9);
        allowed.Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedSupport);
        allowed.Where(v => v.Depth == "CV_32F").Should().OnlyContain(v =>
            v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
            v.FailureCode == "IMAGE_NONFINITE_INPUT");

        contract.Variants.Where(v => v.Channels == 2 && v.Depth is "CV_8U" or "CV_16U" or "CV_32F")
            .Should().OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED");

        contract.Variants.Where(v => v.Depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F")
            .Should().HaveCount(16)
            .And.OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public void ValidateParameters_ShouldNeverBlockSatisfiedByInputPortsCenterParameters()
    {
        var sut = new PolarUnwrapOperator(NullLogger<PolarUnwrapOperator>.Instance);
        using var doc = JsonDocument.Parse("""{"obj":{"bad":1}}""");

        foreach (var dirtyCenter in new object[]
                 {
                     "NOT_A_NUMBER",
                     "NaN",
                     "Infinity",
                     "-Infinity",
                     "1e309",
                     true,
                     "12,5",
                     doc.RootElement.GetProperty("obj").Clone()
                 })
        {
            var op = CreateOperator(
                ("CenterX", dirtyCenter),
                ("CenterY", dirtyCenter),
                ("InnerRadius", 10),
                ("OuterRadius", 50));

            sut.ValidateParameters(op).IsValid.Should().BeTrue(
                "ValidateParameters runs without connection topology and must not block SatisfiedByInputPorts fallback CenterX/CenterY");
        }

        var metadata = new OperatorFactory().GetMetadata(OperatorType.PolarUnwrap)!;
        var satisfiedPorts = new HashSet<string>(["Center"], StringComparer.OrdinalIgnoreCase);
        var violations = OperatorParameterConstraintEvaluator.Validate(
            metadata,
            new Dictionary<string, object?>
            {
                ["CenterX"] = "<pending>",
                ["CenterY"] = "<pending>"
            },
            requireExplicitResourceConfiguration: true,
            satisfiedInputPorts: satisfiedPorts);
        violations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void ParameterParsing_UnderNonEnglishCultures_ShouldEnforceInvariantCultureAndStrictTypes(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            using var jsonDoc = JsonDocument.Parse("""{"inner":20.0,"outer":80.0,"start":"15.5","end":195.5,"width":360.0,"wp":"false"}""");
            var root = jsonDoc.RootElement;

            var validOp = CreateOperator(
                ("InnerRadius", root.GetProperty("inner").Clone()),
                ("OuterRadius", "80.0"),
                ("StartAngle", root.GetProperty("start").Clone()),
                ("EndAngle", root.GetProperty("end").Clone()),
                ("OutputWidth", root.GetProperty("width").Clone()),
                ("UseWarpPolar", root.GetProperty("wp").Clone()),
                ("CenterX", "64.25"),
                ("CenterY", 48.0));

            PolarUnwrapCore.ValidateParameters(validOp).IsValid.Should().BeTrue();
            PolarUnwrapCore.TryResolveRuntimeSettings(validOp, inputs: null, out var settings, out var err)
                .Should().BeTrue(err);
            settings.Parameters.InnerRadius.Should().Be(20);
            settings.Parameters.OuterRadius.Should().Be(80);
            settings.Parameters.StartAngle.Should().BeApproximately(15.5, 1e-12);
            settings.Parameters.EndAngle.Should().BeApproximately(195.5, 1e-12);
            settings.Parameters.AngleSpan.Should().BeApproximately(180.0, 1e-12);
            settings.Parameters.ResolvedWidth.Should().Be(360);
            settings.Parameters.ResolvedHeight.Should().Be(60);
            settings.Parameters.UseWarpPolar.Should().BeFalse();
            settings.Center.X.Should().BeApproximately(64.25, 1e-12);
            settings.Center.Y.Should().BeApproximately(48.0, 1e-12);

            // Reject German/Turkish comma decimals and thousands-like ambiguous strings
            PolarUnwrapCore.ValidateParameters(CreateOperator(("StartAngle", "15,5"))).IsValid.Should().BeFalse();
            PolarUnwrapCore.ValidateParameters(CreateOperator(("EndAngle", "180,25"))).IsValid.Should().BeFalse();
            PolarUnwrapCore.ValidateParameters(CreateOperator(("OuterRadius", "100,0"))).IsValid.Should().BeFalse();
            PolarUnwrapCore.TryResolveRuntimeSettings(CreateOperator(("CenterX", "60,5")), null, out _, out _)
                .Should().BeFalse();

            // Direct boxed non-finite float/double parser verification
            PolarUnwrapCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
            PolarUnwrapCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
            PolarUnwrapCore.TryParseStrictDouble(double.NegativeInfinity, out _).Should().BeFalse();
            PolarUnwrapCore.TryParseStrictDouble(float.NaN, out _).Should().BeFalse();
            PolarUnwrapCore.TryParseStrictDouble(float.PositiveInfinity, out _).Should().BeFalse();
            PolarUnwrapCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
            PolarUnwrapCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();
            PolarUnwrapCore.TryParseStrictInt(float.NegativeInfinity, out _).Should().BeFalse();
            PolarUnwrapCore.TryResolveAngleSpan(double.NaN, 360.0, out _, out _, out _).Should().BeFalse();
            PolarUnwrapCore.TryResolveAngleSpan(0.0, double.PositiveInfinity, out _, out _, out _).Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Theory]
    [InlineData("InnerRadius", -1)]
    [InlineData("InnerRadius", 100001)]
    [InlineData("InnerRadius", 10.5)]
    [InlineData("InnerRadius", "10.5")]
    [InlineData("InnerRadius", true)]
    [InlineData("InnerRadius", "abc")]
    [InlineData("OuterRadius", 0)]
    [InlineData("OuterRadius", -5)]
    [InlineData("OuterRadius", 100001)]
    [InlineData("OuterRadius", 50.25)]
    [InlineData("OuterRadius", false)]
    [InlineData("StartAngle", "1e309")]
    [InlineData("StartAngle", -3600.1)]
    [InlineData("StartAngle", 3600.1)]
    [InlineData("StartAngle", true)]
    [InlineData("StartAngle", "NaN")]
    [InlineData("EndAngle", "-Infinity")]
    [InlineData("EndAngle", -3601.0)]
    [InlineData("EndAngle", 3601.0)]
    [InlineData("EndAngle", "Infinity")]
    [InlineData("OutputWidth", -1)]
    [InlineData("OutputWidth", 20001)]
    [InlineData("OutputWidth", 180.5)]
    [InlineData("OutputWidth", true)]
    [InlineData("UseWarpPolar", "not_a_bool")]
    [InlineData("UseWarpPolar", 1)]
    public void ValidateParameters_WithMalformedOrOutOfRangeUnconditionalParams_ShouldFailClosed(string name, object badValue)
    {
        var op = CreateOperator((name, badValue));
        PolarUnwrapCore.ValidateParameters(op).IsValid.Should().BeFalse();
        PolarUnwrapCore.TryResolveRuntimeSettings(op, null, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(50, 50)]
    [InlineData(60, 40)]
    [InlineData(0, 20001)] // OutputHeight = 20001 > MaxOutputDimension (20000)
    public void ValidateParameters_WithInvalidRadiiOrExcessiveHeight_ShouldFailClosed(int inner, int outer)
    {
        var op = CreateOperator(("InnerRadius", inner), ("OuterRadius", outer), ("OutputWidth", 100));
        PolarUnwrapCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(45.0, 45.0)]       // Zero span
    [InlineData(0.0, 0.0)]         // Zero span
    [InlineData(360.0, 0.0)]       // -360 deg difference wraps to 0 deg degenerate smear -> must fail closed!
    [InlineData(720.0, 360.0)]     // -360 deg difference -> must fail closed!
    [InlineData(400.0, 0.0)]       // -400 deg difference (< -360) -> must fail closed!
    [InlineData(0.0, 360.001)]     // > 360 deg span -> must fail closed!
    [InlineData(-180.0, 270.0)]    // 450 deg span -> must fail closed!
    [InlineData(359.9999999, 0.0)] // -359.9999999 + 360 = 1e-7 < 1e-6 -> must fail closed!
    public void ValidateParameters_WithZeroNegativeOrOverFullCircleAngleSpan_ShouldFailClosed(double start, double end)
    {
        var op = CreateOperator(("StartAngle", start), ("EndAngle", end));
        PolarUnwrapCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void OutputDimensionDerivation_ShouldEnforceMinOnePixelAndProtectAgainstAutoWidthAndPixelBudgetOverflow()
    {
        // Tiny arc & tiny radius: auto-derived width < 0.5 px must clamp to >= 1 px
        var tinyOp = CreateOperator(
            ("InnerRadius", 0),
            ("OuterRadius", 1),
            ("StartAngle", 0.0),
            ("EndAngle", 0.1),
            ("OutputWidth", 0));
        PolarUnwrapCore.TryResolveParameters(tinyOp, out var tinyParams, out var tinyErr).Should().BeTrue(tinyErr);
        tinyParams.ResolvedWidth.Should().Be(1);
        tinyParams.ResolvedHeight.Should().Be(1);

        // Large-radius shallow arc (thin annulus): Inner=89850, Outer=90000 (Height=150), Span=4 deg -> AutoWidth=6283 -> Valid!
        var shallowArcOp = CreateOperator(
            ("InnerRadius", 89850),
            ("OuterRadius", 90000),
            ("StartAngle", -2.0),
            ("EndAngle", 2.0),
            ("OutputWidth", 0));
        PolarUnwrapCore.TryResolveParameters(shallowArcOp, out var arcParams, out var arcErr).Should().BeTrue(arcErr);
        arcParams.ResolvedHeight.Should().Be(150);
        arcParams.ResolvedWidth.Should().Be(6283);
        arcParams.AngleSpan.Should().BeApproximately(4.0, 1e-12);
        arcParams.IsFullCircle.Should().BeFalse();

        // Auto-derived width exceeding MaxOutputDimension (20000): Outer=5000, FullCircle -> 2*pi*5000 = 31416 > 20000 -> Fail closed!
        var autoOverflowOp = CreateOperator(
            ("InnerRadius", 4900),
            ("OuterRadius", 5000),
            ("StartAngle", 0.0),
            ("EndAngle", 360.0),
            ("OutputWidth", 0));
        PolarUnwrapCore.ValidateParameters(autoOverflowOp).IsValid.Should().BeFalse();

        // Total pixel budget OOM guard: 20000 x 10000 = 200M pixels > 67,108,864 -> Fail closed!
        var pixelBudgetOverflowOp = CreateOperator(
            ("InnerRadius", 0),
            ("OuterRadius", 10000),
            ("OutputWidth", 20000));
        PolarUnwrapCore.ValidateParameters(pixelBudgetOverflowOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveCenter_ShouldPrioritizeDynamicCenterPortAcrossFormatsAndIsolateDirtyStaticParams()
    {
        var dirtyStaticOp = CreateOperator(
            ("CenterX", "CORRUPTED_STATIC_X"),
            ("CenterY", "NaN"));

        using var jsonObjDoc = JsonDocument.Parse("""{"x": 42.5, "Y": 73.25}""");
        using var jsonArrDoc = JsonDocument.Parse("""[42.5, 73.25]""");

        var legacyHashtable = new Hashtable { ["X"] = 42.5, ["y"] = 73.25 };

        var payloads = new object[]
        {
            new Position(42.5, 73.25),
            new Point(42, 73),
            new Point2f(42.5f, 73.25f),
            new Point2d(42.5, 73.25),
            (42.5, 73.25),
            (42.5f, 73.25f),
            (42, 73),
            new Dictionary<string, object> { ["X"] = 42.5, ["Y"] = 73.25 },
            legacyHashtable,
            jsonObjDoc.RootElement.Clone(),
            jsonArrDoc.RootElement.Clone(),
            "42.5, 73.25",
            "(42.5, 73.25)",
            "[42.5, 73.25]",
            """{"X":42.5,"Y":73.25}""",
            new double[] { 42.5, 73.25 },
            new CustomCenterDto(42.5, 73.25)
        };

        foreach (var payload in payloads)
        {
            var inputs = new Dictionary<string, object> { ["Center"] = payload };
            var ok = PolarUnwrapCore.TryResolveRuntimeSettings(dirtyStaticOp, inputs, out var settings, out var err);
            ok.Should().BeTrue($"payload type {payload.GetType().Name} failed: {err}");
            settings.CenterSource.Should().Be(PolarCenterSource.InputPort);
            settings.Center.X.Should().BeApproximately(payload is Point or (int, int) ? 42.0 : 42.5, 1e-5);
            settings.Center.Y.Should().BeApproximately(payload is Point or (int, int) ? 73.0 : 73.25, 1e-5);
        }
    }

    [Fact]
    public void TryResolveCenter_WhenCenterPortAbsentOrNull_ShouldFallbackToStaticParamsWithMetadataZeroDefault()
    {
        // Structural absence of CenterX/CenterY must match metadata DefaultValue = 0
        var emptyOp = CreateOperator();
        PolarUnwrapCore.TryResolveRuntimeSettings(emptyOp, inputs: null, out var defaultSettings, out var err1)
            .Should().BeTrue(err1);
        defaultSettings.CenterSource.Should().Be(PolarCenterSource.Parameters);
        defaultSettings.Center.Should().Be(new Position(0.0, 0.0));

        // Center = null or JsonValueKind.Null falls back to static CenterX/CenterY
        var staticOp = CreateOperator(("CenterX", 128), ("CenterY", 96));
        using var nullJsonDoc = JsonDocument.Parse("null");

        var nullDict = new Dictionary<string, object> { ["Center"] = null! };
        PolarUnwrapCore.TryResolveRuntimeSettings(staticOp, nullDict, out var fromNull, out var err2)
            .Should().BeTrue(err2);
        fromNull.CenterSource.Should().Be(PolarCenterSource.Parameters);
        fromNull.Center.Should().Be(new Position(128.0, 96.0));

        var jsonNullDict = new Dictionary<string, object> { ["Center"] = nullJsonDoc.RootElement.Clone() };
        PolarUnwrapCore.TryResolveRuntimeSettings(staticOp, jsonNullDict, out var fromJsonNull, out var err3)
            .Should().BeTrue(err3);
        fromJsonNull.CenterSource.Should().Be(PolarCenterSource.Parameters);
        fromJsonNull.Center.Should().Be(new Position(128.0, 96.0));

        // Invalid static CenterX/CenterY must fail closed at runtime when Center port is absent/null
        foreach (var badStatic in new object[] { "bad", "NaN", "Infinity", "-Infinity", true, 1e12 })
        {
            var badOp = CreateOperator(("CenterX", badStatic), ("CenterY", 10));
            PolarUnwrapCore.TryResolveRuntimeSettings(badOp, nullDict, out _, out _).Should().BeFalse();
        }
    }

    [Fact]
    public void TryResolveCenter_WhenCenterPortConnectedWithMalformedOrNonFinitePayload_ShouldFailClosedWithoutFallback()
    {
        var validStaticOp = CreateOperator(("CenterX", 60), ("CenterY", 60));
        using var badJsonObj = JsonDocument.Parse("""{"X": 60}""");
        using var badJsonArr = JsonDocument.Parse("""[60, 70, 80]""");

        var malformedPayloads = new object[]
        {
            new Position(double.NaN, 60.0),
            new Position(60.0, double.NegativeInfinity),
            new Position(1e300, 60.0), // Float overflow hazard
            new Point2f(float.NaN, 10f),
            new Point2f(10f, float.PositiveInfinity),
            new Point2d(double.PositiveInfinity, 10.0),
            "invalid_point",
            "   ",
            "10, 20, 30",
            true,
            new Dictionary<string, object> { ["X"] = 50.0 }, // Missing Y
            new Dictionary<string, object> { ["X"] = double.NaN, ["Y"] = 50.0 },
            new Dictionary<string, object> { ["X"] = 50.0, ["Y"] = double.PositiveInfinity },
            new Dictionary<string, object>(StringComparer.Ordinal) { ["x"] = 10.0, ["X"] = 20.0, ["Y"] = 30.0 }, // Duplicate conflicting X
            new double[] { 10.0, 20.0, 30.0 },
            badJsonObj.RootElement.Clone(),
            badJsonArr.RootElement.Clone()
        };

        foreach (var badPayload in malformedPayloads)
        {
            var inputs = new Dictionary<string, object> { ["Center"] = badPayload };
            PolarUnwrapCore.TryResolveRuntimeSettings(validStaticOp, inputs, out _, out var error)
                .Should().BeFalse($"malformed Center payload '{badPayload}' must fail closed instead of falling back to static CenterX/CenterY");
            error.Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void BuildRemapTables_FullCircleVsPartialArcAndCrossZero_ShouldMatchExactPolarMathematics()
    {
        var center = new Position(100.0, 80.0);

        // 1. Full circle (0..360, W=4): periodic sampling [0, 90, 180, 270] without duplicating 0/360 seam!
        PolarUnwrapCore.BuildRemapTables(
            center,
            innerRadius: 10,
            outerRadius: 12,
            startAngle: 0.0,
            angleSpan: 360.0,
            isFullCircle: true,
            outputWidth: 4,
            out var fullMapX,
            out var fullMapY);

        fullMapX.Should().HaveCount(8); // W=4, H=2
        // Row y=0 (r=10): angles 0, 90, 180, 270
        fullMapX[0].Should().BeApproximately(110.0f, 1e-4f);
        fullMapY[0].Should().BeApproximately(80.0f, 1e-4f);
        fullMapX[1].Should().BeApproximately(100.0f, 1e-4f);
        fullMapY[1].Should().BeApproximately(90.0f, 1e-4f);
        fullMapX[2].Should().BeApproximately(90.0f, 1e-4f);
        fullMapY[2].Should().BeApproximately(80.0f, 1e-4f);
        fullMapX[3].Should().BeApproximately(100.0f, 1e-4f);
        fullMapY[3].Should().BeApproximately(70.0f, 1e-4f);
        // Row y=1 (r=11) at 0 deg:
        fullMapX[4].Should().BeApproximately(111.0f, 1e-4f);
        fullMapY[4].Should().BeApproximately(80.0f, 1e-4f);

        // 2. Cross-zero clockwise partial arc (Start=300, End=60 => AngleSpan=120, W=5 => [300, 330, 0, 30, 60])
        var crossZeroOp = CreateOperator(
            ("CenterX", 100),
            ("CenterY", 80),
            ("InnerRadius", 20),
            ("OuterRadius", 21),
            ("StartAngle", 300.0),
            ("EndAngle", 60.0),
            ("OutputWidth", 5));
        PolarUnwrapCore.TryResolveRuntimeSettings(crossZeroOp, null, out var arcSettings, out var arcErr)
            .Should().BeTrue(arcErr);
        arcSettings.Parameters.AngleSpan.Should().BeApproximately(120.0, 1e-12);
        arcSettings.Parameters.IsFullCircle.Should().BeFalse();

        // Partial arc must NOT use WarpPolar (avoids secondary Resize blur and row quantization)
        PolarUnwrapCore.CanUseExactWarpPolar(arcSettings, out _, out _).Should().BeFalse();

        PolarUnwrapCore.BuildRemapTables(arcSettings, out var arcMapX, out var arcMapY);
        arcMapX.Should().HaveCount(5);
        // Midpoint x=2 must be exactly 0 deg => (100 + 20, 80) = (120, 80)
        arcMapX[2].Should().BeApproximately(120.0f, 1e-4f);
        arcMapY[2].Should().BeApproximately(80.0f, 1e-4f);
        // Endpoints x=0 (300 deg: cos=0.5, sin=-sqrt(3)/2) and x=4 (60 deg: cos=0.5, sin=+sqrt(3)/2)
        arcMapX[0].Should().BeApproximately(110.0f, 1e-4f);
        arcMapY[0].Should().BeApproximately((float)(80.0 - (20.0 * Math.Sqrt(3.0) / 2.0)), 1e-4f);
        arcMapX[4].Should().BeApproximately(110.0f, 1e-4f);
        arcMapY[4].Should().BeApproximately((float)(80.0 + (20.0 * Math.Sqrt(3.0) / 2.0)), 1e-4f);
    }

    [Fact]
    public void CanUseExactWarpPolar_AndDistantCenterPrecision_ShouldPreventPhaseDriftAndFloatCancellation()
    {
        // Aligned shifted full circle: Start=90, End=450, W=180 => exact row 45 => eligible!
        var alignedOp = CreateOperator(
            ("CenterX", 60),
            ("CenterY", 60),
            ("InnerRadius", 10),
            ("OuterRadius", 50),
            ("StartAngle", 90.0),
            ("EndAngle", 450.0),
            ("OutputWidth", 180),
            ("UseWarpPolar", true));
        PolarUnwrapCore.TryResolveRuntimeSettings(alignedOp, null, out var alignedSettings, out _).Should().BeTrue();
        PolarUnwrapCore.CanUseExactWarpPolar(alignedSettings, out var startRow, out _).Should().BeTrue();
        startRow.Should().Be(45);

        // Non-aligned fractional StartAngle: Start=12.3, End=372.3, W=180 => exactRow=6.15 => falls back to exact Remap!
        var fractionalStartOp = CreateOperator(
            ("CenterX", 60),
            ("CenterY", 60),
            ("InnerRadius", 10),
            ("OuterRadius", 50),
            ("StartAngle", 12.3),
            ("EndAngle", 372.3),
            ("OutputWidth", 180),
            ("UseWarpPolar", true));
        PolarUnwrapCore.TryResolveRuntimeSettings(fractionalStartOp, null, out var fracSettings, out _).Should().BeTrue();
        PolarUnwrapCore.CanUseExactWarpPolar(fracSettings, out _, out _).Should().BeFalse();

        // Distant center (-89500.37, 240.12) with r=89800: double cancellation gives exact 299.63f without Point2f float loss
        var distantArcOp = CreateOperator(
            ("InnerRadius", 89800),
            ("OuterRadius", 89801),
            ("StartAngle", -1.0),
            ("EndAngle", 1.0),
            ("OutputWidth", 3));
        var distantInputs = new Dictionary<string, object> { ["Center"] = new Position(-89500.37, 240.12) };
        PolarUnwrapCore.TryResolveRuntimeSettings(distantArcOp, distantInputs, out var distantSettings, out var distErr)
            .Should().BeTrue(distErr);
        PolarUnwrapCore.BuildRemapTables(distantSettings, out var dMapX, out var dMapY);
        // Middle sample x=1 is 0 deg: -89500.37 + 89800.0 = 299.63
        dMapX[1].Should().BeApproximately(299.63f, 1e-4f);
        dMapY[1].Should().BeApproximately(240.12f, 1e-4f);

        // IEEE-754 tiny negative angle normalization edge: NormalizeAngle(-1e-17) must stay in [0, 360) and never equal 360.0
        var normTinyNeg = PolarUnwrapCore.NormalizeAngle(-1e-17);
        normTinyNeg.Should().BeGreaterOrEqualTo(0.0).And.BeLessThan(360.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithoutNativeOpenCvImage_ShouldRespectCancellationAndFailClosedOnMissingImage()
    {
        var sut = new PolarUnwrapOperator(NullLogger<PolarUnwrapOperator>.Instance);
        var op = CreateOperator();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<Task> cancelledAct = () => sut.ExecuteAsync(op, null, cts.Token);
        await cancelledAct.Should().ThrowAsync<OperationCanceledException>();

        var missingResult = await sut.ExecuteAsync(op, null);
        missingResult.IsSuccess.Should().BeFalse();
        missingResult.ErrorMessage.Should().Contain("Input image");
    }

    [Fact]
    public void TryResolveRuntimeSettings_DuplicateParametersAndCenterPortConflictAndCancellation_ShouldBehaveFailClosed()
    {
        var dupParamOp = CreateOperator(("OuterRadius", 100), ("outerradius", 120));
        PolarUnwrapCore.ValidateParameters(dupParamOp).IsValid.Should().BeFalse();

        var op = CreateOperator(("InnerRadius", 10), ("OuterRadius", 60));
        var dupPortInputs = new Dictionary<string, object>
        {
            ["Center"] = new Position(50, 50),
            ["center"] = new Position(60, 60)
        };
        PolarUnwrapCore.TryResolveRuntimeSettings(op, dupPortInputs, out _, out var portErr).Should().BeFalse();
        portErr.Should().Contain("Ambiguous");

        PolarUnwrapCore.TryResolveRuntimeSettings(op, null, out var settings, out var okErr).Should().BeTrue(okErr);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Action act = () => PolarUnwrapCore.BuildRemapTables(settings, out _, out _, cts.Token);
        act.Should().Throw<OperationCanceledException>();
    }

    private static Operator CreateOperator(params (string Name, object? Value)[] parameters)
    {
        var op = new Operator("PolarUnwrap", OperatorType.PolarUnwrap, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value));
        }

        return op;
    }
}
