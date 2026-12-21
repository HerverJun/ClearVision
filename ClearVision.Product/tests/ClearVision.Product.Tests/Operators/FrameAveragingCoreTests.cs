using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class FrameAveragingCoreTests : IDisposable
{
    private readonly IDisposable _authorityScope = TestExecutionAuthorityScope.Enter();

    public void Dispose() => _authorityScope.Dispose();

    [Fact]
    public void OperatorMetadata_ShouldKeepVersion101_DeclareDependencies_AndExpose28ExactVariantsWithoutUnknownOrMinMax()
    {
        var operatorClrType = typeof(FrameAveragingOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.0.1");
        meta.CategoryId.Should().Be(OperatorCategoryId.ImagePreprocessing);

        var providerAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(FrameAveragingImageContractProvider));

        var dependencyAttrs = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .ToArray();
        dependencyAttrs.Select(attr => attr.DependencyType).Should().Contain(
        [
            typeof(FrameAveragingCore),
            typeof(FrameAveragingWindowStore),
            typeof(FrameAveragingImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);
        dependencyAttrs.Select(attr => attr.SourcePath)
            .Should().Contain("ClearVision.Product/src/ClearVision.Product.Core/Services/ExecutionAuthorityContext.cs");

        var paramRules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        paramRules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);
        paramRules.Select(r => r.Parameter)
            .Should().BeEquivalentTo("FrameCount", "Mode");

        var outputRules = operatorClrType
            .GetCustomAttributes<OperatorOutputRuleAttribute>(inherit: false)
            .Select(r => r.Output)
            .ToArray();
        outputRules.Should().BeEquivalentTo("Image", "FrameCount");

        var contracts = OperatorImageContractResolver.Resolve(
            typeof(FrameAveragingOperator),
            OperatorType.FrameAveraging);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F", "CV_64F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.InputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.OutputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");

        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().OnlyContain(v =>
            v.Mode == "Default" &&
            v.Admission != ImageContractAdmission.Unknown &&
            v.Verification != ImageContractVerification.Unknown &&
            !v.Condition.Contains("MinMax", StringComparison.OrdinalIgnoreCase) &&
            !v.ConversionPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase) &&
            !v.OutputDepthPolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase) &&
            !v.DynamicRangePolicy.Contains("MinMax", StringComparison.OrdinalIgnoreCase));

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(12);
        allowed.Should().OnlyContain(v =>
            v.Verification == ImageContractVerification.VerifiedSupport &&
            (v.Channels == 1 || v.Channels == 3 || v.Channels == 4) &&
            (v.Depth == "CV_8U" || v.Depth == "CV_16U" || v.Depth == "CV_32F" || v.Depth == "CV_64F"));

        var floatingAllowed = allowed.Where(v => v.Depth is "CV_32F" or "CV_64F").ToArray();
        floatingAllowed.Should().HaveCount(6);
        floatingAllowed.Should().OnlyContain(v =>
            v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
            v.FailureCode == FrameAveragingCore.FailureCodeNonFiniteInput);

        var integerAllowed = allowed.Where(v => v.Depth is "CV_8U" or "CV_16U").ToArray();
        integerAllowed.Should().HaveCount(6);
        integerAllowed.Should().OnlyContain(v => v.InputValuePolicy == ImageContractInputValuePolicy.Any);

        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        rejected.Should().HaveCount(16);
        rejected.Should().OnlyContain(v => v.Verification == ImageContractVerification.VerifiedRejection);

        var rejectedTwoChannel = rejected.Where(v => v.Channels == 2).ToArray();
        rejectedTwoChannel.Should().HaveCount(7);
        rejectedTwoChannel.Should().OnlyContain(v => v.FailureCode == FrameAveragingCore.FailureCodeChannelsUnsupported);

        var rejectedSigned = rejected.Where(v => v.Channels != 2).ToArray();
        rejectedSigned.Should().HaveCount(9);
        rejectedSigned.Should().OnlyContain(v =>
            (v.Depth == "CV_8S" || v.Depth == "CV_16S" || v.Depth == "CV_32S") &&
            (v.Channels == 1 || v.Channels == 3 || v.Channels == 4) &&
            v.FailureCode == FrameAveragingCore.FailureCodeDepthUnsupported);
    }

    [Fact]
    public void TryResolveParameters_AndValidateParameters_ShouldStrictlyEnforceInvariantCultureBoundsAndTypes()
    {
        var sut = new FrameAveragingOperator(NullLogger<FrameAveragingOperator>.Instance);
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            // Default values when omitted or null
            var defaultOp = CreateOperator();
            FrameAveragingCore.TryResolveParameters(defaultOp, out var defaultParams, out var defaultErr)
                .Should().BeTrue(defaultErr);
            defaultParams.FrameCount.Should().Be(8);
            defaultParams.Mode.Should().Be(FrameAveragingMode.Mean);
            defaultParams.CanonicalMode.Should().Be("Mean");
            sut.ValidateParameters(defaultOp).IsValid.Should().BeTrue();

            var nullOp = CreateOperator(("FrameCount", null, "int"), ("Mode", null, "enum"));
            FrameAveragingCore.TryResolveParameters(nullOp, out var nullParams, out _)
                .Should().BeTrue();
            nullParams.FrameCount.Should().Be(8);
            nullParams.Mode.Should().Be(FrameAveragingMode.Mean);

            (object RawFrameCount, int ExpectedFrameCount)[] validFrameCounts =
            [
                (1, 1),
                (8, 8),
                (64, 64),
                ((byte)12, 12),
                ((sbyte)16, 16),
                ((short)32, 32),
                ((ushort)48, 48),
                (64L, 64),
                (24u, 24),
                (10UL, 10),
                (8.0, 8),
                (16.0f, 16),
                (64.0m, 64),
                ("1", 1),
                (" 64 ", 64),
                ("+8", 8),
                ("8.0", 8),
                (ParseJsonElement("1"), 1),
                (ParseJsonElement("64.0"), 64),
                (ParseJsonElement("\"32\""), 32)
            ];

            foreach (var (rawFrameCount, expected) in validFrameCounts)
            {
                var op = CreateOperator(("FrameCount", rawFrameCount, "int"));
                FrameAveragingCore.TryResolveParameters(op, out var parsed, out var err)
                    .Should().BeTrue($"FrameCount={rawFrameCount} should be accepted: {err}");
                parsed.FrameCount.Should().Be(expected);
                sut.ValidateParameters(op).IsValid.Should().BeTrue();
            }

            object[] invalidFrameCounts =
            [
                0,
                -1,
                -64,
                65,
                100,
                true,
                false,
                4.5,
                8.25f,
                8.5m,
                "0",
                "65",
                "100",
                "4.5",
                "8,5",
                "1,000",
                "1,6",
                "true",
                "false",
                "NaN",
                "Infinity",
                "-Infinity",
                "∞",
                "-∞",
                "abc",
                "",
                "   ",
                ParseJsonElement("0"),
                ParseJsonElement("65"),
                ParseJsonElement("4.5"),
                ParseJsonElement("true"),
                ParseJsonElement("false"),
                ParseJsonElement("\"1,000\"")
            ];

            foreach (var invalid in invalidFrameCounts)
            {
                var op = CreateOperator(("FrameCount", invalid, "int"));
                FrameAveragingCore.TryResolveParameters(op, out _, out var err)
                    .Should().BeFalse($"FrameCount={invalid} must fail closed");
                err.Should().NotBeNullOrWhiteSpace();
                sut.ValidateParameters(op).IsValid.Should().BeFalse();
            }

            // Boxed non-finite float/double and fractional/boolean raw values directly against TryConvertStrictInt
            foreach (object rawInvalid in new object[]
                     {
                         double.NaN,
                         double.PositiveInfinity,
                         double.NegativeInfinity,
                         float.NaN,
                         float.PositiveInfinity,
                         float.NegativeInfinity,
                         4.5,
                         8.25f,
                         true,
                         false
                     })
            {
                FrameAveragingCore.TryConvertStrictInt(rawInvalid, out _).Should().BeFalse();
            }

            (object RawMode, FrameAveragingMode ExpectedMode, string ExpectedCanonical)[] validModes =
            [
                ("Mean", FrameAveragingMode.Mean, "Mean"),
                ("Median", FrameAveragingMode.Median, "Median"),
                ("  mean  ", FrameAveragingMode.Mean, "Mean"),
                ("MEDIAN", FrameAveragingMode.Median, "Median"),
                ("Mean|时域均值", FrameAveragingMode.Mean, "Mean"),
                ("Median|时域中值", FrameAveragingMode.Median, "Median"),
                ("  median | 时域中值  ", FrameAveragingMode.Median, "Median"),
                (ParseJsonElement("\"Median\""), FrameAveragingMode.Median, "Median"),
                (ParseJsonElement("\"Mean|时域均值\""), FrameAveragingMode.Mean, "Mean")
            ];

            foreach (var (rawMode, expectedMode, expectedCanonical) in validModes)
            {
                var op = CreateOperator(("Mode", rawMode, "enum"));
                FrameAveragingCore.TryResolveParameters(op, out var parsed, out var err)
                    .Should().BeTrue($"Mode={rawMode} should parse: {err}");
                parsed.Mode.Should().Be(expectedMode);
                parsed.CanonicalMode.Should().Be(expectedCanonical);
                sut.ValidateParameters(op).IsValid.Should().BeTrue();
            }

            object[] invalidModes =
            [
                "",
                "   ",
                "WeightedMean",
                "Average",
                "|时域均值",
                "Mean|",
                "Mean|时域均值|Extra",
                true,
                false,
                0,
                1,
                1.0,
                FrameAveragingMode.Median,
                ParseJsonElement("1"),
                ParseJsonElement("true"),
                ParseJsonElement("{}")
            ];

            foreach (var invalidMode in invalidModes)
            {
                var op = CreateOperator(("Mode", invalidMode, "enum"));
                FrameAveragingCore.TryResolveParameters(op, out _, out var err)
                    .Should().BeFalse($"Mode={invalidMode} must fail closed");
                err.Should().NotBeNullOrWhiteSpace();
                sut.ValidateParameters(op).IsValid.Should().BeFalse();
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void DuplicateParameters_AndDuplicateInputKeys_ShouldFailClosed()
    {
        var duplicateFrameCountOp = CreateOperator(
            ("FrameCount", 4, "int"),
            ("framecount", 8, "int"));
        FrameAveragingCore.TryResolveParameters(duplicateFrameCountOp, out _, out var dupFrameErr)
            .Should().BeFalse();
        dupFrameErr.Should().Contain("duplicate parameter");

        var duplicateModeOp = CreateOperator(
            ("Mode", "Mean", "enum"),
            ("mode", "Median", "enum"));
        FrameAveragingCore.TryResolveParameters(duplicateModeOp, out _, out var dupModeErr)
            .Should().BeFalse();
        dupModeErr.Should().Contain("duplicate parameter");

        var duplicateInputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Image"] = "first",
            ["image"] = "second"
        };
        FrameAveragingCore.TryGetInputEntryCaseInsensitive(
                duplicateInputs,
                "Image",
                out _,
                out _,
                out _,
                out var keyError)
            .Should().BeFalse();
        keyError.Should().Contain("Ambiguous duplicate input keys");

        var lowerInputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["image"] = "payload"
        };
        FrameAveragingCore.TryGetInputEntryCaseInsensitive(
                lowerInputs,
                "Image",
                out var matchedKey,
                out var hasValue,
                out var payload,
                out var okErr)
            .Should().BeTrue(okErr);
        matchedKey.Should().Be("image");
        hasValue.Should().BeTrue();
        payload.Should().Be("payload");
    }

    [Fact]
    public void TryValidateImageLayout_ShouldClassifyAll28DepthChannelCombinationsAndNonFiniteFlags()
    {
        foreach (var depth in new[] { "CV_8U", "CV_16U", "CV_32F", "CV_64F" })
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                FrameAveragingCore.TryValidateImageLayout(depth, channels, hasNonFiniteFloatValues: false, out var code, out var err)
                    .Should().BeTrue($"{depth}C{channels} finite must be allowed");
                code.Should().BeEmpty();
                err.Should().BeEmpty();
            }

            FrameAveragingCore.TryValidateImageLayout(depth, 2, hasNonFiniteFloatValues: false, out var c2Code, out _)
                .Should().BeFalse();
            c2Code.Should().Be(FrameAveragingCore.FailureCodeChannelsUnsupported);
        }

        foreach (var signedDepth in new[] { "CV_8S", "CV_16S", "CV_32S" })
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                FrameAveragingCore.TryValidateImageLayout(signedDepth, channels, hasNonFiniteFloatValues: false, out var depthCode, out _)
                    .Should().BeFalse();
                depthCode.Should().Be(FrameAveragingCore.FailureCodeDepthUnsupported);
            }

            FrameAveragingCore.TryValidateImageLayout(signedDepth, 2, hasNonFiniteFloatValues: false, out var c2SignedCode, out _)
                .Should().BeFalse();
            c2SignedCode.Should().Be(FrameAveragingCore.FailureCodeChannelsUnsupported);
        }

        foreach (var floatDepth in new[] { "CV_32F", "CV_64F" })
        {
            FrameAveragingCore.TryValidateImageLayout(floatDepth, 1, hasNonFiniteFloatValues: true, out var nonFiniteCode, out var nonFiniteErr)
                .Should().BeFalse();
            nonFiniteCode.Should().Be(FrameAveragingCore.FailureCodeNonFiniteInput);
            nonFiniteErr.Should().Contain(FrameAveragingCore.FailureCodeNonFiniteInput);
        }
    }

    [Fact]
    public void MeanMode_UnsignedIntegerAnd64FrameWindow_ShouldMatchOpenCvRoundingAndFullCapacitySliding()
    {
        // OpenCV cvRound (ToEven): (0+1)/2 = 0, (1+2)/2 = 2, (20+30)/2 = 25, (50+90)/2 = 70
        var byteMean = FrameAveragingCore.ComputeMeanByte(
        [
            [0, 1, 20, 50],
            [1, 2, 30, 90]
        ]);
        byteMean.Should().Equal(0, 2, 25, 70);

        var uint16Mean = FrameAveragingCore.ComputeMeanUInt16(
        [
            [0, 1, 65530, 10000],
            [1, 2, 65534, 30000]
        ]);
        uint16Mean.Should().Equal(0, 2, 65532, 20000);

        // Full 64-frame sliding window capacity + 65th frame rollover
        using var store = new FrameAveragingWindowStore();
        var key = ExecutionStateKey.ForOperator(Guid.NewGuid());
        var params64 = new FrameAveragingParameters(64, FrameAveragingMode.Mean, "Mean");
        var t0 = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);

        for (var i = 1; i <= 64; i++)
        {
            store.TryProcessFrameUInt16(
                    key,
                    [(ushort)(i * 100)],
                    width: 1,
                    height: 1,
                    channels: 1,
                    params64,
                    t0.AddSeconds(i),
                    out var fused,
                    out var count,
                    out var err)
                .Should().BeTrue(err);
            count.Should().Be(i);
            if (i == 64)
            {
                // Average of 100, 200, ..., 6400 = (100 + 6400) / 2 = 3250
                fused[0].Should().Be(3250);
            }
        }

        // 65th frame (6500) evicts frame 1 (100): average of 200..6500 = (200 + 6500) / 2 = 3350
        store.TryProcessFrameUInt16(
                key,
                [6500],
                width: 1,
                height: 1,
                channels: 1,
                params64,
                t0.AddSeconds(65),
                out var rolledOut,
                out var rolledCount,
                out _)
            .Should().BeTrue();
        rolledCount.Should().Be(64);
        rolledOut[0].Should().Be(3350);
    }

    [Fact]
    public void MeanMode_ShouldPreventExtremeFloat64Overflow_AndEliminateSlidingWindowCancellationDrift()
    {
        // 1. Extreme CV_64F [1.5e308, 1.5e308] must equal 1.5e308 without overflowing double.MaxValue
        var extremeMean = FrameAveragingCore.ComputeMeanFloat64(
        [
            [1.5e308, -1.5e308, 1e-320],
            [1.5e308, -1.5e308, 3e-320]
        ]);
        extremeMean[0].Should().Be(1.5e308);
        extremeMean[1].Should().Be(-1.5e308);
        extremeMean[2].Should().Be(2e-320);

        // 11 frames and 64 frames of double.MaxValue must remain finite double.MaxValue (never +Infinity)
        var elevenMax = Enumerable.Range(0, 11).Select(_ => new[] { double.MaxValue, -double.MaxValue }).ToArray();
        var elevenMean = FrameAveragingCore.ComputeMeanFloat64(elevenMax);
        double.IsFinite(elevenMean[0]).Should().BeTrue();
        elevenMean[0].Should().Be(double.MaxValue);
        elevenMean[1].Should().Be(-double.MaxValue);

        var sixtyFourMax = Enumerable.Range(0, 64).Select(_ => new[] { double.MaxValue }).ToArray();
        var sixtyFourMean = FrameAveragingCore.ComputeMeanFloat64(sixtyFourMax);
        double.IsFinite(sixtyFourMean[0]).Should().BeTrue();
        sixtyFourMean[0].Should().Be(double.MaxValue);

        // Opposite-sign extreme cancellation + small residual: [-1.5e308, 1.5e308, 3.0] -> exact 1.0
        var canceledMean = FrameAveragingCore.ComputeMeanFloat64(
        [
            [-1.5e308],
            [1.5e308],
            [3.0]
        ]);
        canceledMean[0].Should().Be(1.0);

        // 2. Zero drift after a huge frame slides out of the window (old Add/Subtract accumulator failed here!)
        using var store = new FrameAveragingWindowStore();
        var stateKey = ExecutionStateKey.ForOperator(Guid.NewGuid());
        var parameters = new FrameAveragingParameters(2, FrameAveragingMode.Mean, "Mean");
        var t0 = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);

        store.TryProcessFrameFloat64(stateKey, [1e100], 1, 1, 1, parameters, t0, out _, out var c1, out _).Should().BeTrue();
        c1.Should().Be(1);

        store.TryProcessFrameFloat64(stateKey, [1.0], 1, 1, 1, parameters, t0.AddSeconds(1), out _, out var c2, out _).Should().BeTrue();
        c2.Should().Be(2);

        store.TryProcessFrameFloat64(stateKey, [3.0], 1, 1, 1, parameters, t0.AddSeconds(2), out var afterSlideOut64, out var c3, out _).Should().BeTrue();
        c3.Should().Be(2);
        afterSlideOut64[0].Should().Be(2.0);

        var stateKey32 = ExecutionStateKey.ForOperator(Guid.NewGuid());
        store.TryProcessFrameFloat32(stateKey32, [1e30f], 1, 1, 1, parameters, t0, out _, out _, out _).Should().BeTrue();
        store.TryProcessFrameFloat32(stateKey32, [1.0f], 1, 1, 1, parameters, t0.AddSeconds(1), out _, out _, out _).Should().BeTrue();
        store.TryProcessFrameFloat32(stateKey32, [3.0f], 1, 1, 1, parameters, t0.AddSeconds(2), out var afterSlideOut32, out _, out _).Should().BeTrue();
        afterSlideOut32[0].Should().Be(2.0f);
    }

    [Fact]
    public void MedianMode_ShouldKeepDiscreteUpperMedianForUnsignedIntegers_AndSignAwareSafeMidpointForFloats()
    {
        // Discrete CV_8U and CV_16U: even frame count [10, 20, 30, 200] -> upper median samples[2] = 30
        var byteEven = FrameAveragingCore.ComputeMedianByte(
        [
            [10, 0],
            [20, 255],
            [30, 0],
            [200, 0]
        ]);
        byteEven.Should().Equal(30, 0);

        var uint16Even = FrameAveragingCore.ComputeMedianUInt16(
        [
            [1000],
            [2000],
            [3000],
            [50000]
        ]);
        uint16Even.Should().Equal(3000);

        // Continuous CV_64F even frame count:
        // [-1e308, 1e308] -> (lower + upper) * 0.5 = 0.0 (no upper - lower overflow!)
        // [1e308, 1.6e308] -> lower + (upper - lower) * 0.5 = 1.3e308 (no lower + upper overflow!)
        // [-1.6e308, -1e308] -> -1.3e308
        // [10.0, 20.0, 30.0, 200.0] -> midpoint(20.0, 30.0) = 25.0
        FrameAveragingCore.ComputeSafeMidpoint(-1e308, 1e308).Should().Be(0.0);
        FrameAveragingCore.ComputeSafeMidpoint(1e308, 1.6e308).Should().Be(1.3e308);
        FrameAveragingCore.ComputeSafeMidpoint(-1.6e308, -1e308).Should().Be(-1.3e308);

        var float64TwoFrames = FrameAveragingCore.ComputeMedianFloat64(
        [
            [-1e308, 1.6e308, -1e308],
            [1e308, 1e308, -1.6e308]
        ]);
        float64TwoFrames[0].Should().Be(0.0);
        float64TwoFrames[1].Should().Be(1.3e308);
        float64TwoFrames[2].Should().Be(-1.3e308);

        var float64FourFrames = FrameAveragingCore.ComputeMedianFloat64(
        [
            [200.0, -1.7e308, 1.7e308],
            [10.0, 1e308, 1e308],
            [30.0, -1e308, 0.5e308],
            [20.0, 1.7e308, 1.6e308]
        ]);
        float64FourFrames[0].Should().Be(25.0);
        float64FourFrames[1].Should().Be(0.0);
        float64FourFrames[2].Should().Be(1.3e308);

        // Continuous CV_32F even & odd frame counts
        var float32TwoFrames = FrameAveragingCore.ComputeMedianFloat32(
        [
            [-float.MaxValue, 10.0f],
            [float.MaxValue, 20.0f]
        ]);
        float32TwoFrames[0].Should().Be(0.0f);
        float32TwoFrames[1].Should().Be(15.0f);

        var float32ThreeFrames = FrameAveragingCore.ComputeMedianFloat32(
        [
            [100.0f],
            [10.0f],
            [42.5f]
        ]);
        float32ThreeFrames[0].Should().Be(42.5f);

        // Large buffer (>= 16384 elements) exercises multi-chunk Parallel.For execution deterministically
        const int largeLength = 20000;
        var f1 = Enumerable.Repeat(10.0, largeLength).ToArray();
        var f2 = Enumerable.Repeat(20.0, largeLength).ToArray();
        var f3 = Enumerable.Repeat(30.0, largeLength).ToArray();
        var f4 = Enumerable.Repeat(200.0, largeLength).ToArray();
        var largeMedian = FrameAveragingCore.ComputeMedianFloat64([f4, f2, f1, f3]);
        largeMedian.Should().HaveCount(largeLength);
        largeMedian.Should().OnlyContain(v => v == 25.0);
    }

    [Fact]
    public async Task WindowStore_AndOperatorPreGate_ShouldNeverContaminateBufferedHistoryWhenFrameOrParameterIsInvalid()
    {
        using var store = new FrameAveragingWindowStore();
        var key64 = ExecutionStateKey.ForOperator(Guid.NewGuid());
        var mean3 = new FrameAveragingParameters(3, FrameAveragingMode.Mean, "Mean");
        var t0 = new DateTime(2026, 12, 19, 1, 0, 0, DateTimeKind.Utc);

        // Buffer 2 valid CV_64F C3 frames: [10, 20, 30] and [30, 40, 50]
        store.TryProcessFrameFloat64(key64, [10.0, 20.0, 30.0], 1, 1, 3, mean3, t0, out var out1, out var cnt1, out _)
            .Should().BeTrue();
        cnt1.Should().Be(1);
        out1.Should().Equal(10.0, 20.0, 30.0);

        store.TryProcessFrameFloat64(key64, [30.0, 40.0, 50.0], 1, 1, 3, mean3, t0.AddSeconds(1), out var out2, out var cnt2, out _)
            .Should().BeTrue();
        cnt2.Should().Be(2);
        out2.Should().Equal(20.0, 30.0, 40.0);

        // Attempt to inject NaN, +Infinity, -Infinity, invalid channels (C2), invalid FrameCount (0), mismatched length
        store.TryProcessFrameFloat64(key64, [double.NaN, 1.0, 1.0], 1, 1, 3, mean3, t0.AddSeconds(2), out _, out _, out var nanErr)
            .Should().BeFalse();
        nanErr.Should().Contain(FrameAveragingCore.FailureCodeNonFiniteInput);

        store.TryProcessFrameFloat64(key64, [1.0, double.PositiveInfinity, 1.0], 1, 1, 3, mean3, t0.AddSeconds(3), out _, out _, out var posInfErr)
            .Should().BeFalse();
        posInfErr.Should().Contain(FrameAveragingCore.FailureCodeNonFiniteInput);

        store.TryProcessFrameFloat64(key64, [1.0, 1.0, double.NegativeInfinity], 1, 1, 3, mean3, t0.AddSeconds(4), out _, out _, out var negInfErr)
            .Should().BeFalse();
        negInfErr.Should().Contain(FrameAveragingCore.FailureCodeNonFiniteInput);

        store.TryProcessFrameFloat64(key64, [1.0, 2.0], 1, 1, 2, mean3, t0.AddSeconds(5), out _, out _, out var chErr)
            .Should().BeFalse();
        chErr.Should().Contain(FrameAveragingCore.FailureCodeChannelsUnsupported);

        var invalidParam = new FrameAveragingParameters(0, FrameAveragingMode.Mean, "Mean");
        store.TryProcessFrameFloat64(key64, [50.0, 60.0, 70.0], 1, 1, 3, invalidParam, t0.AddSeconds(6), out _, out _, out _)
            .Should().BeFalse();

        store.TryProcessFrameFloat64(key64, [50.0, 60.0], 1, 1, 3, mean3, t0.AddSeconds(7), out _, out _, out _)
            .Should().BeFalse();

        // Feed the 3rd valid CV_64F C3 frame: [50, 60, 70] -> MUST fuse seamlessly with prior 2 valid frames!
        store.TryProcessFrameFloat64(key64, [50.0, 60.0, 70.0], 1, 1, 3, mean3, t0.AddSeconds(8), out var out3, out var cnt3, out var okErr)
            .Should().BeTrue(okErr);
        cnt3.Should().Be(3);
        out3.Should().Equal(30.0, 40.0, 50.0);

        // Repeat for CV_32F C4 with Median mode
        var key32 = ExecutionStateKey.ForOperator(Guid.NewGuid());
        var median3 = new FrameAveragingParameters(3, FrameAveragingMode.Median, "Median");
        store.TryProcessFrameFloat32(key32, [10f, 100f, 1f, 255f], 1, 1, 4, median3, t0, out _, out _, out _).Should().BeTrue();
        store.TryProcessFrameFloat32(key32, [30f, 300f, 3f, 255f], 1, 1, 4, median3, t0.AddSeconds(1), out _, out _, out _).Should().BeTrue();

        store.TryProcessFrameFloat32(key32, [float.NaN, 0f, 0f, 0f], 1, 1, 4, median3, t0.AddSeconds(2), out _, out _, out var f32NanErr)
            .Should().BeFalse();
        f32NanErr.Should().Contain(FrameAveragingCore.FailureCodeNonFiniteInput);

        store.TryProcessFrameFloat32(key32, [20f, 200f, 2f, 255f], 1, 1, 4, median3, t0.AddSeconds(3), out var f32Out, out var f32Cnt, out _)
            .Should().BeTrue();
        f32Cnt.Should().Be(3);
        f32Out.Should().Equal(20f, 200f, 2f, 255f);

        // Operator ExecuteAsync pre-gates (zero OpenCV call needed) must also fail closed cleanly
        using var sut = new FrameAveragingOperator(NullLogger<FrameAveragingOperator>.Instance);
        var badParamOp = CreateOperator(("FrameCount", 0, "int"));
        var badParamResult = await sut.ExecuteAsync(badParamOp, null);
        badParamResult.IsSuccess.Should().BeFalse();
        badParamResult.ErrorMessage.Should().Contain("FrameCount");

        var missingImgOp = CreateOperator(("FrameCount", 4, "int"), ("Mode", "Mean", "enum"));
        var missingImgResult = await sut.ExecuteAsync(missingImgOp, new Dictionary<string, object>());
        missingImgResult.IsSuccess.Should().BeFalse();
        missingImgResult.ErrorMessage.Should().Contain("Input image is required");
    }

    [Fact]
    public void WindowStore_ShouldResetOnValidLayoutChange_TrimOnFrameCountShrink_AndEvictExpiredTtlStates()
    {
        var ttl = TimeSpan.FromMinutes(30);
        var cleanupInterval = TimeSpan.FromMinutes(5);
        using var store = new FrameAveragingWindowStore(ttl, cleanupInterval);

        var nodeA = ExecutionStateKey.ForOperator(Guid.NewGuid());
        var nodeB = ExecutionStateKey.ForOperator(Guid.NewGuid());
        var nodeC = ExecutionStateKey.ForOperator(Guid.NewGuid());
        var t0 = new DateTime(2026, 12, 19, 2, 0, 0, DateTimeKind.Utc);
        var mean4 = new FrameAveragingParameters(4, FrameAveragingMode.Mean, "Mean");

        // Node A: buffer 3 frames, then dynamically shrink FrameCount to 2 -> keeps recent 2 frames
        store.TryProcessFrameByte(nodeA, [10, 10, 10, 10], 2, 2, 1, mean4, t0, out _, out _, out _).Should().BeTrue();
        store.TryProcessFrameByte(nodeA, [50, 50, 50, 50], 2, 2, 1, mean4, t0.AddSeconds(1), out _, out _, out _).Should().BeTrue();
        store.TryProcessFrameByte(nodeA, [90, 90, 90, 90], 2, 2, 1, new FrameAveragingParameters(2, FrameAveragingMode.Mean, "Mean"), t0.AddSeconds(2), out var shrunkOut, out var shrunkCnt, out _)
            .Should().BeTrue();
        shrunkCnt.Should().Be(2);
        shrunkOut.Should().Equal(70, 70, 70, 70);

        // Node A: valid resolution change (2x2 -> 1x1) resets buffer to 1
        store.TryProcessFrameByte(nodeA, [120], 1, 1, 1, mean4, t0.AddSeconds(3), out var resizedOut, out var resizedCnt, out _)
            .Should().BeTrue();
        resizedCnt.Should().Be(1);
        resizedOut.Should().Equal(120);

        // Node A: valid depth change (CV_8U -> CV_16U) resets buffer to 1
        store.TryProcessFrameUInt16(nodeA, [4000], 1, 1, 1, mean4, t0.AddSeconds(4), out var depthChangedOut, out var depthChangedCnt, out _)
            .Should().BeTrue();
        depthChangedCnt.Should().Be(1);
        depthChangedOut.Should().Equal(4000);

        // Node B: touched at t0 and refreshed at t0 + 20 min
        store.TryProcessFrameByte(nodeB, [20], 1, 1, 1, mean4, t0, out _, out _, out _).Should().BeTrue();
        store.TryProcessFrameByte(nodeB, [40], 1, 1, 1, mean4, t0.AddMinutes(20), out _, out var bCnt2, out _).Should().BeTrue();
        bCnt2.Should().Be(2);
        store.ActiveStateCount.Should().Be(2);

        // At t0 + 31 min: Node C processes a frame, triggering periodic TTL cleanup.
        // Node A (last touched ~t0, age > 30m) is evicted; Node B (last touched t0 + 20m, age = 11m) survives!
        store.TryProcessFrameByte(nodeC, [99], 1, 1, 1, mean4, t0.AddMinutes(31), out _, out _, out _).Should().BeTrue();
        store.ActiveStateCount.Should().Be(2); // Node B + Node C

        store.TryProcessFrameByte(nodeB, [60], 1, 1, 1, mean4, t0.AddMinutes(31).AddSeconds(1), out var bOut3, out var bCnt3, out _)
            .Should().BeTrue();
        bCnt3.Should().Be(3);
        bOut3.Should().Equal(40);

        // Node A starts fresh at FrameCount = 1 after having been evicted
        store.TryProcessFrameUInt16(nodeA, [1000], 1, 1, 1, mean4, t0.AddMinutes(31).AddSeconds(2), out var aFreshOut, out var aFreshCnt, out _)
            .Should().BeTrue();
        aFreshCnt.Should().Be(1);
        aFreshOut.Should().Equal(1000);

        store.ClearAll();
        store.ActiveStateCount.Should().Be(0);
    }

    [Fact]
    public async Task WindowStore_ConcurrentMultiNodeExecution_AndFormalVsDraftScope_ShouldRemainStrictlyIsolated()
    {
        using var store = new FrameAveragingWindowStore();
        var sharedOperatorId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var flowId = Guid.NewGuid();
        var principal = ExecutionPrincipal.System();

        ExecutionStateKey formalKey;
        using (ExecutionAuthorityContext.Enter(new ExecutionAuthorityScope(
                   Guid.NewGuid(), projectId, Guid.NewGuid(), flowId, Guid.NewGuid(),
                   ExecutionSnapshotSource.PersistedProject, ExecutionRunMode.FormalPrimary,
                   "formal-hash", principal, new Dictionary<string, string>())))
        {
            formalKey = ExecutionStateKey.ForOperator(sharedOperatorId);
        }

        ExecutionStateKey draftKey;
        using (ExecutionAuthorityContext.Enter(new ExecutionAuthorityScope(
                   Guid.NewGuid(), projectId, Guid.NewGuid(), flowId, Guid.NewGuid(),
                   ExecutionSnapshotSource.Draft, ExecutionRunMode.Preview,
                   "draft-hash", principal, new Dictionary<string, string>())))
        {
            draftKey = ExecutionStateKey.ForOperator(sharedOperatorId);
        }

        formalKey.Should().NotBe(draftKey);
        var mean3 = new FrameAveragingParameters(3, FrameAveragingMode.Mean, "Mean");
        var baseUtc = new DateTime(2026, 12, 19, 3, 0, 0, DateTimeKind.Utc);

        store.TryProcessFrameFloat64(formalKey, [10.0], 1, 1, 1, mean3, baseUtc, out _, out _, out _).Should().BeTrue();
        store.TryProcessFrameFloat64(draftKey, [900.0], 1, 1, 1, mean3, baseUtc.AddSeconds(1), out var draftOut, out var draftCnt, out _)
            .Should().BeTrue();
        draftCnt.Should().Be(1);
        draftOut[0].Should().Be(900.0);

        store.TryProcessFrameFloat64(formalKey, [30.0], 1, 1, 1, mean3, baseUtc.AddSeconds(2), out var formalOut, out var formalCnt, out _)
            .Should().BeTrue();
        formalCnt.Should().Be(2);
        formalOut[0].Should().Be(20.0);

        store.ClearAll();

        const int nodeCount = 8;
        const int framesPerNode = 32;
        var keys = Enumerable.Range(0, nodeCount)
            .Select(_ => ExecutionStateKey.ForOperator(Guid.NewGuid()))
            .ToArray();
        var parameters = new FrameAveragingParameters(8, FrameAveragingMode.Mean, "Mean");

        var tasks = Enumerable.Range(0, nodeCount).Select(nodeIdx => Task.Run(() =>
        {
            var expectedConstant = (nodeIdx + 1) * 100.0;
            var key = keys[nodeIdx];
            for (var f = 0; f < framesPerNode; f++)
            {
                var ok = store.TryProcessFrameFloat64(
                    key,
                    [expectedConstant, expectedConstant + 1.0, expectedConstant + 2.0],
                    width: 1,
                    height: 1,
                    channels: 3,
                    parameters,
                    baseUtc.AddMilliseconds(f),
                    out var fused,
                    out var buffered,
                    out var err);
                ok.Should().BeTrue(err);
                buffered.Should().Be(Math.Min(f + 1, parameters.FrameCount));
                fused.Should().Equal(expectedConstant, expectedConstant + 1.0, expectedConstant + 2.0);
            }
        }));

        await Task.WhenAll(tasks);
        store.ActiveStateCount.Should().Be(nodeCount);
    }

    private static Operator CreateOperator(params (string Name, object? Value, string DataType)[] parameters)
    {
        var op = new Operator("FrameAveraging", OperatorType.FrameAveraging, 0, 0);
        foreach (var (name, value, dataType) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, dataType, value!));
        }

        return op;
    }

    private static JsonElement ParseJsonElement(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
