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
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class CornerDetectionCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110DependenciesCnfRulesAndComplete28VariantImageContracts()
    {
        var operatorClrType = typeof(CornerDetectionOperator);
        var providerClrType = typeof(CornerDetectionImageContractProvider);

        providerClrType.IsPublic.Should().BeTrue();
        providerClrType.IsSealed.Should().BeTrue();

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var providerAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(CornerDetectionImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(typeof(CornerDetectionCore));
        dependencies.Should().Contain(typeof(CornerDetectionImageContractProvider));
        dependencies.Should().Contain(typeof(OperatorImageDepthHelper));

        // 单参数单条 CNF [OperatorParameterRule] 校验
        var ruleAttrs = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        ruleAttrs.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);
        ruleAttrs.Select(r => r.Parameter).Should().BeEquivalentTo(["HarrisK", "SubPixWinSize"]);

        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.CornerDetection)!;
        var shiTomasiStates = ResolveStatesByName(metadata, new Dictionary<string, object?>
        {
            ["Method"] = "ShiTomasi",
            ["EnableSubPixel"] = true
        });
        shiTomasiStates["HarrisK"].EffectiveDisabled.Should().BeTrue();
        shiTomasiStates["HarrisK"].EffectiveVisible.Should().BeFalse();
        shiTomasiStates["HarrisK"].EffectiveIgnored.Should().BeTrue();
        shiTomasiStates["SubPixWinSize"].EffectiveDisabled.Should().BeFalse();
        shiTomasiStates["SubPixWinSize"].EffectiveVisible.Should().BeTrue();
        shiTomasiStates["SubPixWinSize"].EffectiveIgnored.Should().BeFalse();

        var harrisNoSubPixStates = ResolveStatesByName(metadata, new Dictionary<string, object?>
        {
            ["Method"] = "Harris",
            ["EnableSubPixel"] = false
        });
        harrisNoSubPixStates["HarrisK"].EffectiveDisabled.Should().BeFalse();
        harrisNoSubPixStates["HarrisK"].EffectiveVisible.Should().BeTrue();
        harrisNoSubPixStates["HarrisK"].EffectiveIgnored.Should().BeFalse();
        harrisNoSubPixStates["SubPixWinSize"].EffectiveDisabled.Should().BeTrue();
        harrisNoSubPixStates["SubPixWinSize"].EffectiveVisible.Should().BeFalse();
        harrisNoSubPixStates["SubPixWinSize"].EffectiveIgnored.Should().BeTrue();

        // 28 变体权威图像契约完整性（零 Unknown、无 MinMax 隐式策略）
        var contracts = OperatorImageContractResolver.Resolve(operatorClrType, OperatorType.CornerDetection);
        var imageContract = contracts.Should().ContainSingle(c => c.InputPort == "Image").Subject;
        imageContract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        imageContract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        imageContract.SupportedChannels.Should().Equal(1, 3, 4);
        imageContract.NativeDepths.Should().Equal("CV_8U", "CV_32F");
        imageContract.Variants.Should().HaveCount(28);
        imageContract.Variants.Should().NotContain(v =>
            v.Admission == ImageContractAdmission.Unknown ||
            v.Verification == ImageContractVerification.Unknown);

        foreach (var depth in new[] { "CV_8U", "CV_16U", "CV_32F" })
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var variant = imageContract.Variants.Single(v => v.Depth == depth && v.Channels == channels);
                variant.Admission.Should().Be(ImageContractAdmission.Allowed);
                if (depth == "CV_32F")
                {
                    variant.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                    variant.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
                }
            }

            var twoCh = imageContract.Variants.Single(v => v.Depth == depth && v.Channels == 2);
            twoCh.Admission.Should().Be(ImageContractAdmission.Rejected);
            twoCh.Verification.Should().Be(ImageContractVerification.VerifiedRejection);
            twoCh.FailureCode.Should().Be("IMAGE_CHANNELS_UNSUPPORTED");
        }

        foreach (var rejectedDepth in new[] { "CV_8S", "CV_16S", "CV_32S", "CV_64F" })
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                var variant = imageContract.Variants.Single(v => v.Depth == rejectedDepth && v.Channels == channels);
                variant.Admission.Should().Be(ImageContractAdmission.Rejected);
                variant.Verification.Should().Be(ImageContractVerification.VerifiedRejection);
                variant.FailureCode.Should().Be("IMAGE_DEPTH_UNSUPPORTED");
            }
        }
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void TryResolveParameters_UnderCommaDecimalCultures_ShouldParseInvariantAndRejectInvalidLiterals(string cultureName)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            using var jsonDoc = JsonDocument.Parse(
                """{"maxCorners": 150.0, "quality": "0.025", "minDist": 12.5, "block": "5.0", "k": "0.06", "enableSub": "true", "win": 4.0, "frac": 7.5}""");
            var root = jsonDoc.RootElement;

            var validOp = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = "harris",
                ["MaxCorners"] = root.GetProperty("maxCorners"),
                ["QualityLevel"] = root.GetProperty("quality"),
                ["MinDistance"] = root.GetProperty("minDist"),
                ["BlockSize"] = root.GetProperty("block"),
                ["HarrisK"] = root.GetProperty("k"),
                ["EnableSubPixel"] = root.GetProperty("enableSub"),
                ["SubPixWinSize"] = root.GetProperty("win")
            });

            CornerDetectionCore.TryResolveParameters(validOp, out var resolved, out var err).Should().BeTrue(err);
            resolved.Method.Should().Be(CornerDetectionMethod.Harris);
            resolved.MaxCorners.Should().Be(150);
            resolved.QualityLevel.Should().BeApproximately(0.025, 1e-12);
            resolved.MinDistance.Should().BeApproximately(12.5, 1e-12);
            resolved.BlockSize.Should().Be(5);
            resolved.EffectiveHarrisK.Should().BeApproximately(0.06, 1e-12);
            resolved.EnableSubPixel.Should().BeTrue();
            resolved.EffectiveSubPixWinSize.Should().Be(4);
            CreateSut().ValidateParameters(validOp).IsValid.Should().BeTrue();

            object?[] badInts = [3.5, 3.25f, "3.5", "3,0", "100,0", "NaN", "1e400", true, false, root.GetProperty("frac")];
            foreach (var badInt in badInts)
            {
                var op = CreateOperator(new Dictionary<string, object?> { ["BlockSize"] = badInt });
                CornerDetectionCore.TryResolveParameters(op, out _, out _).Should().BeFalse($"BlockSize={badInt} must fail");
                CreateSut().ValidateParameters(op).IsValid.Should().BeFalse();
            }

            object?[] badDoubles = ["0,01", "10,5", "NaN", "Infinity", "-Infinity", "1e400", "-1e400", "abc", true];
            foreach (var badDouble in badDoubles)
            {
                var op = CreateOperator(new Dictionary<string, object?> { ["MinDistance"] = badDouble });
                CornerDetectionCore.TryResolveParameters(op, out _, out _).Should().BeFalse($"MinDistance={badDouble} must fail");
                CreateSut().ValidateParameters(op).IsValid.Should().BeFalse();
            }

            // 直接校验原生非有限浮点装箱对象拒绝
            CornerDetectionCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
            CornerDetectionCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
            CornerDetectionCore.TryParseStrictDouble(double.NegativeInfinity, out _).Should().BeFalse();
            CornerDetectionCore.TryParseStrictDouble(float.NaN, out _).Should().BeFalse();
            CornerDetectionCore.TryParseStrictDouble(float.PositiveInfinity, out _).Should().BeFalse();
            CornerDetectionCore.TryParseStrictInt(double.NaN, out _).Should().BeFalse();
            CornerDetectionCore.TryParseStrictInt(double.PositiveInfinity, out _).Should().BeFalse();
            CornerDetectionCore.TryParseStrictInt(float.NaN, out _).Should().BeFalse();
            CornerDetectionCore.TryParseStrictInt((long)int.MaxValue + 1L, out _).Should().BeFalse();

            object?[] badBools = [0, 1, "1", "0", "yes", "not_a_bool", 1.0];
            foreach (var badBool in badBools)
            {
                var op = CreateOperator(new Dictionary<string, object?> { ["EnableSubPixel"] = badBool });
                CornerDetectionCore.TryResolveParameters(op, out _, out _).Should().BeFalse($"EnableSubPixel={badBool} must fail");
                CreateSut().ValidateParameters(op).IsValid.Should().BeFalse();
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Fact]
    public void ConditionalParameterIsolation_ShiTomasiAndDisabledSubPixel_ShouldIgnoreHiddenInvalidValues()
    {
        object?[] invalidHarrisKValues = [-1.0, 0.0, 0.25, 0.5, "NaN", "Infinity", "1e400", "invalid-k", true];
        foreach (var badHarrisK in invalidHarrisKValues)
        {
            var shiTomasiOp = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = "ShiTomasi",
                ["HarrisK"] = badHarrisK
            });

            CornerDetectionCore.TryResolveParameters(shiTomasiOp, out var shiResolved, out var shiError)
                .Should().BeTrue($"ShiTomasi must isolate HarrisK={badHarrisK}, got: {shiError}");
            shiResolved.Method.Should().Be(CornerDetectionMethod.ShiTomasi);
            shiResolved.EffectiveHarrisK.Should().Be(CornerDetectionCore.DefaultHarrisK);
            CreateSut().ValidateParameters(shiTomasiOp).IsValid.Should().BeTrue();

            var harrisOp = CreateOperator(new Dictionary<string, object?>
            {
                ["Method"] = "Harris",
                ["HarrisK"] = badHarrisK
            });
            CornerDetectionCore.TryResolveParameters(harrisOp, out _, out var harrisError).Should().BeFalse();
            harrisError.Should().Contain("HarrisK");
            CreateSut().ValidateParameters(harrisOp).IsValid.Should().BeFalse();
        }

        object?[] invalidWinSizes = [-5, 0, 33, 999, 5.5, "NaN", "1e400", "bad-win", false];
        foreach (var badWin in invalidWinSizes)
        {
            var subPixOffOp = CreateOperator(new Dictionary<string, object?>
            {
                ["EnableSubPixel"] = false,
                ["SubPixWinSize"] = badWin
            });

            CornerDetectionCore.TryResolveParameters(subPixOffOp, out var offResolved, out var offError)
                .Should().BeTrue($"EnableSubPixel=false must isolate SubPixWinSize={badWin}, got: {offError}");
            offResolved.EnableSubPixel.Should().BeFalse();
            offResolved.EffectiveSubPixWinSize.Should().Be(CornerDetectionCore.DefaultSubPixWinSize);
            CreateSut().ValidateParameters(subPixOffOp).IsValid.Should().BeTrue();

            var subPixOnOp = CreateOperator(new Dictionary<string, object?>
            {
                ["EnableSubPixel"] = true,
                ["SubPixWinSize"] = badWin
            });
            CornerDetectionCore.TryResolveParameters(subPixOnOp, out _, out var onError).Should().BeFalse();
            onError.Should().Contain("SubPixWinSize");
            CreateSut().ValidateParameters(subPixOnOp).IsValid.Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("Method", "FAST")]
    [InlineData("Method", "")]
    [InlineData("MaxCorners", 0)]
    [InlineData("MaxCorners", -5)]
    [InlineData("MaxCorners", 5001)]
    [InlineData("QualityLevel", 0.0)]
    [InlineData("QualityLevel", -1e-6)]
    [InlineData("QualityLevel", 1.0)]
    [InlineData("QualityLevel", 1.0001)]
    [InlineData("MinDistance", -0.01)]
    [InlineData("MinDistance", 10000.01)]
    [InlineData("BlockSize", 0)]
    [InlineData("BlockSize", 1)]
    [InlineData("BlockSize", 32)]
    public void TryResolveParameters_WithOutOfDomainValues_ShouldFailClosed(string paramName, object invalidValue)
    {
        var op = CreateOperator(new Dictionary<string, object?> { [paramName] = invalidValue });

        CornerDetectionCore.TryResolveParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain(paramName);
        CreateSut().ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveParameters_AtValidOpenAndClosedDomainBoundaries_ShouldSucceed()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["Method"] = "Harris",
            ["MaxCorners"] = 5000,
            ["QualityLevel"] = 0.999999,
            ["MinDistance"] = 0.0,
            ["BlockSize"] = 2,
            ["HarrisK"] = 0.2499,
            ["EnableSubPixel"] = true,
            ["SubPixWinSize"] = 1
        });

        CornerDetectionCore.TryResolveParameters(op, out var resolved, out var err).Should().BeTrue(err);
        resolved.MaxCorners.Should().Be(5000);
        resolved.QualityLevel.Should().BeApproximately(0.999999, 1e-12);
        resolved.MinDistance.Should().Be(0.0);
        resolved.BlockSize.Should().Be(2);
        resolved.EffectiveHarrisK.Should().BeApproximately(0.2499, 1e-12);
        resolved.EffectiveSubPixWinSize.Should().Be(1);
    }

    [Theory]
    [InlineData(120, 120, true, 5, 0, false, 0)]   // 0 角点空集绝不执行 CornerSubPix
    [InlineData(120, 120, false, 5, 10, false, 0)] // 关闭亚像素绝不执行 CornerSubPix
    [InlineData(1, 1, true, 5, 1, false, 0)]       // 极小图像 (< 7 px) 自动跳过防 OpenCV 断言崩溃
    [InlineData(6, 6, true, 5, 2, false, 0)]       // 6x6 不满足 2*1+5=7，自动跳过
    [InlineData(20, 6, true, 5, 2, false, 0)]      // 单边 < 7 px 同样跳过
    [InlineData(7, 7, true, 5, 2, true, 1)]        // 7x7 钳位半窗至 1 (2*1+5=7)
    [InlineData(10, 10, true, 5, 3, true, 2)]      // 10x10 钳位半窗至 2 (2*2+5=9 <= 10)
    [InlineData(14, 14, true, 5, 4, true, 4)]      // 14x14 钳位半窗至 4 (2*4+5=13 <= 14)
    [InlineData(14, 100, true, 5, 4, true, 4)]     // 短边限制钳位半窗至 4
    [InlineData(15, 15, true, 5, 4, true, 5)]      // 15x15 刚好满足 2*5+5=15
    [InlineData(200, 200, true, 11, 8, true, 11)]  // 常规大图保持请求半窗
    public void PlanSubPixelWindow_ShouldGuaranteeOpenCvCornerSubPixSafetyInvariant(
        int width,
        int height,
        bool enableSubPixel,
        int requestedWin,
        int cornerCount,
        bool expectedRun,
        int expectedHalfWin)
    {
        var plan = CornerDetectionCore.PlanSubPixelWindow(width, height, enableSubPixel, requestedWin, cornerCount);

        plan.ShouldRunSubPixel.Should().Be(expectedRun);
        plan.EffectiveHalfWindow.Should().Be(expectedHalfWin);

        if (plan.ShouldRunSubPixel)
        {
            plan.EffectiveHalfWindow.Should().BeGreaterThanOrEqualTo(1);
            width.Should().BeGreaterThanOrEqualTo((2 * plan.EffectiveHalfWindow) + 5);
            height.Should().BeGreaterThanOrEqualTo((2 * plan.EffectiveHalfWindow) + 5);
        }
    }

    [Fact]
    public void SanitizeAndFinalizeCorners_ShouldHandleEmptySetFallbackOnNaNOutOfBoundsOrSaddleDriftAndDeduplicate()
    {
        // 1. 0 角点空集安全返回
        CornerDetectionCore.SanitizeAndFinalizeCorners([], null, 100, 100, 5, 10.0).Should().BeEmpty();
        CornerDetectionCore.SanitizeAndFinalizeCorners(null, null, 100, 100, 5, 10.0).Should().BeEmpty();

        // 2. NaN / Infinity / 跳出图像边界 [0, W-1]x[0, H-1] / 超出搜索半窗漂移 -> 回退原像素角点；坍缩重复点 -> 保留高响应前序点
        CornerPoint2D[] raw =
        [
            new(20.0, 30.0),  // 正常亚像素收敛
            new(50.0, 60.0),  // 精化出现 NaN -> 回退 (50, 60)
            new(10.0, 10.0),  // 精化越界 (-0.2, 10.0) -> 回退 (10, 10)
            new(99.0, 80.0),  // 精化越界 (99.3, 80.0) 超过 W-1=99 -> 回退 (99, 80)
            new(40.0, 40.0),  // 鞍点病态漂移至 (48.0, 40.0) (> 5 + 0.5) -> 回退 (40, 40)
            new(21.0, 30.0),  // 精化后与第 0 点坍缩至几乎同一位置 -> 被去重抑制
            new(-0.0, -0.0)   // -0.0 规范化为 +0.0
        ];

        CornerPoint2D[] refined =
        [
            new(20.37, 29.84),
            new(double.NaN, 60.1),
            new(-0.2, 10.0),
            new(99.3, 80.0),
            new(48.0, 40.0),
            new(20.375, 29.842),
            new(-0.0, -0.0)
        ];

        var finalized = CornerDetectionCore.SanitizeAndFinalizeCorners(
            raw,
            refined,
            imageWidth: 100,
            imageHeight: 90,
            effectiveHalfWindow: 5,
            minDistance: 10.0);

        finalized.Should().Equal(
            new CornerPoint2D(20.37, 29.84),
            new CornerPoint2D(50.0, 60.0),
            new CornerPoint2D(10.0, 10.0),
            new CornerPoint2D(99.0, 80.0),
            new CornerPoint2D(40.0, 40.0),
            new CornerPoint2D(0.0, 0.0));

        BitConverter.DoubleToInt64Bits(finalized[^1].X).Should().Be(BitConverter.DoubleToInt64Bits(0.0));
        BitConverter.DoubleToInt64Bits(finalized[^1].Y).Should().Be(BitConverter.DoubleToInt64Bits(0.0));
    }

    [Fact]
    public void TryPlanFloatWorkingRange_ShouldDetectConstantImagesAndPreventFloat32OverflowOrUnderflow()
    {
        CornerDetectionCore.TryPlanFloatWorkingRange(0.0, 0.0, out var allZero, out _).Should().BeTrue();
        allZero.IsConstant.Should().BeTrue();

        CornerDetectionCore.TryPlanFloatWorkingRange(42.5, 42.5, out var flatConst, out _).Should().BeTrue();
        flatConst.IsConstant.Should().BeTrue();

        CornerDetectionCore.TryPlanFloatWorkingRange(0.0, 1.0, out var unitRange, out _).Should().BeTrue();
        unitRange.IsConstant.Should().BeFalse();
        unitRange.NeedsAffineScaling.Should().BeFalse();

        CornerDetectionCore.TryPlanFloatWorkingRange(0.0, 1e-12, out var microRange, out _).Should().BeTrue();
        microRange.NeedsAffineScaling.Should().BeTrue();
        microRange.SubtractOffsetFirst.Should().BeTrue();
        microRange.ScaleFactor.Should().BeGreaterThan(1e10);

        CornerDetectionCore.TryPlanFloatWorkingRange(1e8, 1e8 + 10.0, out var highBias, out _).Should().BeTrue();
        highBias.NeedsAffineScaling.Should().BeTrue();
        highBias.SubtractOffsetFirst.Should().BeTrue();
        highBias.OffsetToSubtract.Should().Be(1e8);
        highBias.ScaleFactor.Should().BeApproximately(25.5, 1e-9);

        CornerDetectionCore.TryPlanFloatWorkingRange(-2e38, 2e38, out var extremeWide, out _).Should().BeTrue();
        extremeWide.NeedsAffineScaling.Should().BeTrue();
        extremeWide.SubtractOffsetFirst.Should().BeFalse("subtracting -2e38 from +2e38 in float32 would overflow FLT_MAX");
        extremeWide.ScaleFactor.Should().BeGreaterThan(1e-38);

        CornerDetectionCore.TryPlanFloatWorkingRange(double.NaN, 1.0, out _, out var nanErr).Should().BeFalse();
        nanErr.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public void TryValidateImageLayout_AndSafeDrawProjection_ShouldEnforceContractsAndFixedPointBounds()
    {
        CornerDetectionCore.TryValidateImageLayout("CV_8U", 1, false, out _).Should().BeTrue();
        CornerDetectionCore.TryValidateImageLayout("CV_16U", 3, false, out _).Should().BeTrue();
        CornerDetectionCore.TryValidateImageLayout("CV_32F", 4, false, out _).Should().BeTrue();

        CornerDetectionCore.TryValidateImageLayout("CV_8U", 2, false, out var chErr).Should().BeFalse();
        chErr.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        CornerDetectionCore.TryValidateImageLayout("CV_64F", 1, false, out var depthErr).Should().BeFalse();
        depthErr.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");

        CornerDetectionCore.TryValidateImageLayout("CV_32F", 1, true, out var nanErr).Should().BeFalse();
        nanErr.Should().Contain("IMAGE_NONFINITE_INPUT");

        CornerDetectionCore.TryProjectToSafeDrawPoint(new CornerPoint2D(19.6, 40.2), 100, 100, out var drawPt).Should().BeTrue();
        drawPt.Should().Be(new SafeDrawPoint2D(20, 40));

        CornerDetectionCore.TryProjectToSafeDrawPoint(new CornerPoint2D(double.NaN, 10.0), 100, 100, out _).Should().BeFalse();
        CornerDetectionCore.TryProjectToSafeDrawPoint(new CornerPoint2D(120.0, 10.0), 100, 100, out _).Should().BeFalse();
        CornerDetectionCore.TryProjectToSafeDrawPoint(new CornerPoint2D(17000.0, 10.0), 20000, 100, out _).Should().BeFalse();
    }

    private static CornerDetectionOperator CreateSut() => new(Substitute.For<ILogger<CornerDetectionOperator>>());

    private static Operator CreateOperator(Dictionary<string, object?>? parameters = null)
    {
        var op = new Operator("CornerDetection", OperatorType.CornerDetection, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "any", value));
            }
        }

        return op;
    }

    private static Dictionary<string, OperatorParameterConstraintState> ResolveStatesByName(
        OperatorMetadata metadata,
        IReadOnlyDictionary<string, object?> values) =>
        OperatorParameterConstraintEvaluator.ResolveStates(metadata, values)
            .GroupBy(item => item.Constraint.Parameter, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
}
