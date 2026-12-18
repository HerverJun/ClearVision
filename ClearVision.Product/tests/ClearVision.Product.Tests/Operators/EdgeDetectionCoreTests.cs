using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.Runtime;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class EdgeDetectionCoreTests
{
    private readonly CannyEdgeOperator _operator = new(Substitute.For<ILogger<CannyEdgeOperator>>());

    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110DependenciesSingleCnfRulesAndComplete28VariantContract()
    {
        var operatorClrType = typeof(CannyEdgeOperator);
        var providerClrType = typeof(EdgeDetectionExactImageContractProvider);

        providerClrType.IsPublic.Should().BeTrue();
        providerClrType.IsSealed.Should().BeTrue();

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var providerAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(EdgeDetectionExactImageContractProvider));

        var depAttrs = operatorClrType.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false).ToArray();
        var depTypes = depAttrs.Where(a => a.DependencyType is not null).Select(a => a.DependencyType!).ToArray();
        depTypes.Should().Contain(typeof(EdgeDetectionCore));
        depTypes.Should().Contain(typeof(EdgeDetectionExactImageContractProvider));
        depTypes.Should().Contain(typeof(OperatorImageDepthHelper));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        depTypes.Should().Contain(typeof(ModelCatalog));
        depAttrs.Select(a => a.SourcePath).Should().Contain(
            "ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs");

        // 每个条件参数最多声明 1 条 CNF [OperatorParameterRule]
        var ruleAttrs = operatorClrType.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray();
        ruleAttrs.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);

        var metadata = new OperatorFactory().GetMetadata(OperatorType.EdgeDetection)!;
        var methodOptions = metadata.Parameters.Single(p => p.Name == "Method").Options!.Select(o => o.Value).ToArray();
        methodOptions.Should().Equal("Canny", "Sobel", "Scharr", "Laplacian", "OnnxEdge");

        var contract = metadata.ImageInputContracts.Should().ContainSingle().Subject;
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");

        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Verification == ImageContractVerification.Unknown);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(9);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(19);

        foreach (var twoCh in contract.Variants.Where(v => v.Channels == 2))
        {
            twoCh.Admission.Should().Be(ImageContractAdmission.Rejected);
            twoCh.FailureCode.Should().Be("IMAGE_CHANNELS_UNSUPPORTED");
            twoCh.Condition.Should().Contain("Unsupported image channel count.");
        }

        foreach (var floatAllowed in contract.Variants.Where(v => v.Depth == "CV_32F" && v.Admission == ImageContractAdmission.Allowed))
        {
            floatAllowed.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
            floatAllowed.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
        }
    }

    [Fact]
    public void ParameterConstraintEvaluator_ShouldIsolateConditionalParametersAcrossAllFiveMethods()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.EdgeDetection)!;

        // 1. OnnxEdge 模式：所有传统梯度参数禁用/隐藏/忽略，ONNX 参数启用
        var onnxStates = ResolveStatesByName(
            metadata,
            new Dictionary<string, object?>
            {
                ["Method"] = "OnnxEdge",
                ["EdgeModelId"] = "edge-v1"
            });
        foreach (var classicalParam in new[]
                 {
                     "AutoThreshold", "Threshold1", "Threshold2", "AutoThresholdStrategy",
                     "AutoThresholdSigma", "EnableGaussianBlur", "GaussianKernelSize", "ApertureSize", "L2Gradient"
                 })
        {
            onnxStates[classicalParam].EffectiveDisabled.Should().BeTrue(classicalParam);
            onnxStates[classicalParam].EffectiveVisible.Should().BeFalse(classicalParam);
            onnxStates[classicalParam].EffectiveIgnored.Should().BeTrue(classicalParam);
        }

        onnxStates["EdgeBinarizationThreshold"].EffectiveDisabled.Should().BeFalse();

        // 2. Scharr 手动模式：Threshold2 与 ApertureSize 被禁用/隐藏/忽略，L2Gradient 与 Threshold1 启用
        var scharrManual = ResolveStatesByName(
            metadata,
            new Dictionary<string, object?>
            {
                ["Method"] = "Scharr",
                ["AutoThreshold"] = false,
                ["EnableGaussianBlur"] = false
            });
        scharrManual["Threshold1"].EffectiveIgnored.Should().BeFalse();
        scharrManual["Threshold2"].EffectiveIgnored.Should().BeTrue();
        scharrManual["ApertureSize"].EffectiveIgnored.Should().BeTrue();
        scharrManual["GaussianKernelSize"].EffectiveIgnored.Should().BeTrue();
        scharrManual["L2Gradient"].EffectiveIgnored.Should().BeFalse();

        // 3. Laplacian 自动阈值（OtsuGradient）：Threshold1/2、AutoThresholdSigma、L2Gradient 全部忽略，ApertureSize 与 AutoThresholdStrategy 启用
        var laplacianAuto = ResolveStatesByName(
            metadata,
            new Dictionary<string, object?>
            {
                ["Method"] = "Laplacian",
                ["AutoThreshold"] = true,
                ["AutoThresholdStrategy"] = "OtsuGradient"
            });
        laplacianAuto["Threshold1"].EffectiveIgnored.Should().BeTrue();
        laplacianAuto["Threshold2"].EffectiveIgnored.Should().BeTrue();
        laplacianAuto["AutoThresholdStrategy"].EffectiveIgnored.Should().BeFalse();
        laplacianAuto["AutoThresholdSigma"].EffectiveIgnored.Should().BeTrue();
        laplacianAuto["L2Gradient"].EffectiveIgnored.Should().BeTrue();
        laplacianAuto["ApertureSize"].EffectiveIgnored.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_ShouldPhysicallyIsolateHiddenDirtyValuesAndPreserveExactLegacyMessages()
    {
        // 1. OnnxEdge 携带全部传统参数的脏值：不应阻断
        var onnxDirty = CreateOp(new Dictionary<string, object?>
        {
            ["Method"] = "OnnxEdge",
            ["ModelCatalogPath"] = "models/catalog.json",
            ["Threshold1"] = -999.0,
            ["Threshold2"] = "NaN",
            ["AutoThreshold"] = "not-bool",
            ["AutoThresholdStrategy"] = "UnknownStrategy",
            ["AutoThresholdSigma"] = -5.0,
            ["EnableGaussianBlur"] = "not-bool",
            ["GaussianKernelSize"] = -5,
            ["ApertureSize"] = "99",
            ["L2Gradient"] = "not-bool"
        });
        _operator.ValidateParameters(onnxDirty).IsValid.Should().BeTrue();

        // 2. OnnxEdge 精确既有报错文案回归
        var onnxEmpty = CreateOp(new Dictionary<string, object?> { ["Method"] = "OnnxEdge" });
        var onnxEmptyRes = _operator.ValidateParameters(onnxEmpty);
        onnxEmptyRes.IsValid.Should().BeFalse();
        onnxEmptyRes.Errors.Should().Contain("OnnxEdge requires EdgeModelPath, EdgeModelId, or ModelCatalogPath.");

        var onnxBadThresh = CreateOp(new Dictionary<string, object?>
        {
            ["Method"] = "OnnxEdge",
            ["EdgeModelPath"] = "edge.onnx",
            ["EdgeBinarizationThreshold"] = -0.1
        });
        var onnxBadThreshRes = _operator.ValidateParameters(onnxBadThresh);
        onnxBadThreshRes.IsValid.Should().BeFalse();
        onnxBadThreshRes.Errors.Should().Contain("EdgeBinarizationThreshold must be between 0 and 1.");

        // 3. AutoThreshold=true + GradientPercentile 时隔离脏 Threshold1/Threshold2/AutoThresholdSigma/EdgeBinarizationThreshold
        var cannyAutoDirty = CreateOp(new Dictionary<string, object?>
        {
            ["Method"] = "Canny",
            ["AutoThreshold"] = true,
            ["AutoThresholdStrategy"] = "GradientPercentile",
            ["Threshold1"] = "NaN",
            ["Threshold2"] = -999.0,
            ["AutoThresholdSigma"] = -99.0,
            ["EnableGaussianBlur"] = false,
            ["GaussianKernelSize"] = -5,
            ["EdgeBinarizationThreshold"] = 99.0
        });
        _operator.ValidateParameters(cannyAutoDirty).IsValid.Should().BeTrue();

        // 4. Scharr 手动模式隔离脏 Threshold2 与 ApertureSize；偶数 GaussianKernelSize=4 自动兼容转为 5
        var scharrDirty = CreateOp(new Dictionary<string, object?>
        {
            ["Method"] = "Scharr",
            ["AutoThreshold"] = false,
            ["Threshold1"] = 35.0,
            ["Threshold2"] = "NaN",
            ["ApertureSize"] = "99",
            ["EnableGaussianBlur"] = true,
            ["GaussianKernelSize"] = 4
        });
        EdgeDetectionCore.TryResolveParameters(scharrDirty, out var scharrSettings, out var scharrErr).Should().BeTrue(scharrErr);
        scharrSettings.EffectiveGaussianKernelSize.Should().Be(5);
        scharrSettings.EffectiveApertureSize.Should().Be(3);

        // 5. Laplacian 手动模式隔离脏 Threshold2 与 L2Gradient
        var laplacianDirty = CreateOp(new Dictionary<string, object?>
        {
            ["Method"] = "Laplacian",
            ["AutoThreshold"] = false,
            ["Threshold1"] = 25.0,
            ["Threshold2"] = -888.0,
            ["L2Gradient"] = "invalid_bool",
            ["ApertureSize"] = "5"
        });
        EdgeDetectionCore.TryResolveParameters(laplacianDirty, out var lapSettings, out var lapErr).Should().BeTrue(lapErr);
        lapSettings.EffectiveApertureSize.Should().Be(5);
    }

    [Fact]
    public void TryResolveParameters_ShouldEnforceInvariantCultureAndRejectThousandsBoolAndNonFinite()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");

            using var doc = JsonDocument.Parse("""{"t1": "42.5", "k": 5.0}""");
            var validOp = CreateOp(new Dictionary<string, object?>
            {
                ["Method"] = "Canny",
                ["Threshold1"] = doc.RootElement.GetProperty("t1").Clone(),
                ["Threshold2"] = "120.25",
                ["GaussianKernelSize"] = doc.RootElement.GetProperty("k").Clone()
            });
            EdgeDetectionCore.TryResolveParameters(validOp, out var parsed, out var err).Should().BeTrue(err);
            parsed.EffectiveThreshold1.Should().Be(42.5);
            parsed.EffectiveThreshold2.Should().Be(120.25);
            parsed.EffectiveGaussianKernelSize.Should().Be(5);

            // 拒绝千分位逗号、法国逗号小数、布尔冒充数值、带小数的整型以及 NaN/Infinity
            _operator.ValidateParameters(CreateOp(new Dictionary<string, object?> { ["Threshold1"] = "42,5" })).IsValid.Should().BeFalse();
            _operator.ValidateParameters(CreateOp(new Dictionary<string, object?> { ["Threshold1"] = "1,000" })).IsValid.Should().BeFalse();
            _operator.ValidateParameters(CreateOp(new Dictionary<string, object?> { ["Threshold1"] = true })).IsValid.Should().BeFalse();
            _operator.ValidateParameters(CreateOp(new Dictionary<string, object?> { ["Threshold1"] = "NaN" })).IsValid.Should().BeFalse();
            _operator.ValidateParameters(CreateOp(new Dictionary<string, object?> { ["Threshold2"] = "Infinity" })).IsValid.Should().BeFalse();
            _operator.ValidateParameters(CreateOp(new Dictionary<string, object?> { ["Threshold2"] = "-Infinity" })).IsValid.Should().BeFalse();
            _operator.ValidateParameters(CreateOp(new Dictionary<string, object?> { ["GaussianKernelSize"] = 5.5 })).IsValid.Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void TryExecuteClassicalFloat32_WithNonFinitePixel_ShouldFailClosedImmediately(float poisonValue)
    {
        var op = CreateOp(new Dictionary<string, object?> { ["Method"] = "Canny" });
        EdgeDetectionCore.TryResolveParameters(op, out var settings, out _).Should().BeTrue();

        var pixels = new float[16 * 16];
        pixels[37] = poisonValue;

        EdgeDetectionCore.TryExecuteClassicalFloat32(pixels, 16, 16, in settings, out _, out var error)
            .Should().BeFalse();
        error.Should().Contain("IMAGE_NONFINITE_INPUT");

        EdgeDetectionCore.TryValidateImageLayout("CV_32F", 1, hasNonFiniteFloatValues: true, out var layoutError)
            .Should().BeFalse();
        layoutError.Should().Contain("IMAGE_NONFINITE_INPUT");

        EdgeDetectionCore.TryValidateImageLayout("CV_8U", 2, hasNonFiniteFloatValues: false, out var channelError)
            .Should().BeFalse();
        channelError.Should().Contain("Unsupported image channel count.");
    }

    [Theory]
    [InlineData("Canny")]
    [InlineData("Sobel")]
    [InlineData("Scharr")]
    [InlineData("Laplacian")]
    public void ExecuteClassicalUInt16_WithSub8BitLsbStep40Over65535_ShouldPreservePrecisionWithout8BitCollapse(string method)
    {
        const int width = 48;
        const int height = 48;
        const int stepX = 24;
        var img16u = new ushort[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // 差值仅 40（远小于 8 位 1 LSB = 257）：若压为 8 位 byte，20000 与 20040 均四舍五入为 78，梯度坍缩为 0
                img16u[(y * width) + x] = x < stepX ? (ushort)20_000 : (ushort)20_040;
            }
        }

        // 在角落锚定 0 与 65535 满量程参考点，证明即便全局满量程跨度为 65535，局部 40/65535 台阶仍不坍缩
        img16u[0] = 0;
        img16u[width - 1] = ushort.MaxValue;

        // 对照验证：若按 8 位字节截断，中心区域完全相等
        byte quantizedLeft = (byte)Math.Round(20_000 * 255.0 / ushort.MaxValue);
        byte quantizedRight = (byte)Math.Round(20_040 * 255.0 / ushort.MaxValue);
        quantizedLeft.Should().Be(quantizedRight, "8-bit byte truncation collapses 20000 and 20040 into byte 78");

        var op = CreateOp(new Dictionary<string, object?>
        {
            ["Method"] = method,
            ["EnableGaussianBlur"] = false,
            ["AutoThreshold"] = false,
            ["Threshold1"] = 0.20,
            ["Threshold2"] = 0.45
        });
        EdgeDetectionCore.TryResolveParameters(op, out var settings, out var err).Should().BeTrue(err);

        var result = EdgeDetectionCore.ExecuteClassicalUInt16(img16u, width, height, in settings);

        // 在远离角落锚点的中部行 y ∈ [10, 38]，台阶边界必须检出边缘，而左右平坦区必须为 0
        var centerStepHits = 0;
        var flatFalsePositives = 0;
        for (var y = 10; y <= 38; y++)
        {
            var rowHasEdge = false;
            var rowEdgeColumns = 0;
            for (var x = 22; x <= 26; x++)
            {
                if (result.EdgeMask[(y * width) + x] == 255)
                {
                    rowHasEdge = true;
                    rowEdgeColumns++;
                }
            }

            if (rowHasEdge)
            {
                centerStepHits++;
            }

            if (method is "Canny" or "Laplacian")
            {
                rowEdgeColumns.Should().Be(1, $"{method} must produce a single-pixel-wide edge along the 16-bit sub-LSB step");
            }

            for (var x = 8; x <= 19; x++)
            {
                if (result.EdgeMask[(y * width) + x] != 0) flatFalsePositives++;
            }

            for (var x = 29; x <= 40; x++)
            {
                if (result.EdgeMask[(y * width) + x] != 0) flatFalsePositives++;
            }
        }

        centerStepHits.Should().Be(29, $"all interior rows must detect the 40/65535 step in {method}");
        flatFalsePositives.Should().Be(0);
    }

    [Fact]
    public void ExecuteClassicalUInt16_WithDarkThermalNoise1Lsb_ShouldNotExplodeUnderDefaultThresholds()
    {
        // 验证绝无隐式 MinMax 噪声放大：全图仅有 1000 与 1002 的 16U 微抖动暗场，在默认阈值 50/150 下必须保持 0 边缘
        const int width = 32;
        const int height = 32;
        var darkNoise = new ushort[width * height];
        for (var i = 0; i < darkNoise.Length; i++)
        {
            darkNoise[i] = (i % 2 == 0) ? (ushort)1000 : (ushort)1002;
        }

        var op = CreateOp(new Dictionary<string, object?> { ["Method"] = "Canny" });
        EdgeDetectionCore.TryResolveParameters(op, out var settings, out _).Should().BeTrue();

        var result = EdgeDetectionCore.ExecuteClassicalUInt16(darkNoise, width, height, in settings);
        result.EdgePixelCount.Should().Be(0);
    }

    [Fact]
    public void ExecuteClassicalFloat32_WithSubLsbUnitRangeStepAndAutoThresholds_ShouldDetectCleanSinglePixelCannyEdges()
    {
        const int width = 48;
        const int height = 48;
        var floatImg = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // 0.3000 -> 0.3010: Δ = 0.001 < 1/255 ≈ 0.00392
                floatImg[(y * width) + x] = (x >= 14 && x < 34 && y >= 14 && y < 34) ? 0.3010f : 0.3000f;
            }
        }

        foreach (var strategy in new[] { "MedianIntensity", "GradientPercentile", "RecallGuardPercentile", "OtsuGradient" })
        {
            var op = CreateOp(new Dictionary<string, object?>
            {
                ["Method"] = "Canny",
                ["AutoThreshold"] = true,
                ["AutoThresholdStrategy"] = strategy,
                ["EnableGaussianBlur"] = true,
                ["GaussianKernelSize"] = 3
            });
            EdgeDetectionCore.TryResolveParameters(op, out var settings, out var err).Should().BeTrue(err);

            EdgeDetectionCore.TryExecuteClassicalFloat32(floatImg, width, height, in settings, out var result, out var execErr)
                .Should().BeTrue(execErr);
            result.Threshold2Used.Should().BeGreaterThan(result.Threshold1Used, strategy);
            result.EdgePixelCount.Should().BeGreaterThan(40, $"strategy {strategy} should recover the float32 sub-LSB rectangle perimeter");
            result.EdgePixelRatio.Should().BeLessThan(0.15, $"strategy {strategy} should keep sparse rectangle contour");
        }
    }

    [Fact]
    public void CannyHysteresis_ShouldKeepConnectedWeakEdgeAndRejectIsolatedWeakEdge()
    {
        const int width = 40;
        const int height = 56;
        var img = new double[width * height];
        Array.Fill(img, 100.0);

        // 上半段 y ∈ [4, 28]：左右对称对比度从 Δ=120 缓变衰减至 Δ=20（强边缘种子连接弱边缘段）
        for (var y = 4; y <= 28; y++)
        {
            var delta = y <= 8
                ? 120.0
                : Math.Max(20.0, 120.0 - ((y - 8) * 8.0));
            for (var x = 0; x < width; x++)
            {
                img[(y * width) + x] = x < 20 ? 100.0 - (0.5 * delta) : 100.0 + (0.5 * delta);
            }
        }

        // 下半段 y ∈ [38, 50]：孤立弱边缘段 Δ=20（梯度 80 ∈ [50, 200)，无强边缘连接）
        for (var y = 38; y <= 50; y++)
        {
            for (var x = 0; x < width; x++)
            {
                img[(y * width) + x] = x < 20 ? 90.0 : 110.0;
            }
        }

        var op = CreateOp(new Dictionary<string, object?>
        {
            ["Method"] = "Canny",
            ["EnableGaussianBlur"] = false,
            ["Threshold1"] = 50.0,
            ["Threshold2"] = 200.0,
            ["ApertureSize"] = "3",
            ["L2Gradient"] = true
        });
        EdgeDetectionCore.TryResolveParameters(op, out var settings, out _).Should().BeTrue();

        var res = EdgeDetectionCore.ExecuteClassicalContinuous(img, width, height, in settings);

        res.EdgeMask[(6 * width) + 19].Should().Be(255, "strong edge seed must be detected");
        res.EdgeMask[(25 * width) + 19].Should().Be(255, "weak edge connected to strong edge must survive hysteresis");
        res.EdgeMask[(44 * width) + 19].Should().Be(0, "isolated weak edge without strong seed must be suppressed");
        res.EdgeMask[(44 * width) + 20].Should().Be(0);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("5")]
    [InlineData("7")]
    public void LaplacianZeroCrossing_ShouldSuppressPureLinearRampAndDetectSharpStepAcrossApertures(string aperture)
    {
        const int width = 40;
        const int height = 40;

        var linearRamp = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                linearRamp[(y * width) + x] = (2.5 * x) + (1.5 * y) + 10.0;
            }
        }

        var op = CreateOp(new Dictionary<string, object?>
        {
            ["Method"] = "Laplacian",
            ["EnableGaussianBlur"] = false,
            ["ApertureSize"] = aperture,
            ["Threshold1"] = 20.0
        });
        EdgeDetectionCore.TryResolveParameters(op, out var settings, out var err).Should().BeTrue(err);

        var rampRes = EdgeDetectionCore.ExecuteClassicalContinuous(linearRamp, width, height, in settings);
        var interiorRampEdges = 0;
        for (var y = 5; y < height - 5; y++)
        {
            for (var x = 5; x < width - 5; x++)
            {
                if (rampRes.EdgeMask[(y * width) + x] != 0)
                {
                    interiorRampEdges++;
                }
            }
        }

        interiorRampEdges.Should().Be(0, $"Laplacian (aperture={aperture}) must have zero second derivative on a pure linear ramp");

        var stepImg = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                stepImg[(y * width) + x] = x < 20 ? 20.0 : 180.0;
            }
        }

        var stepRes = EdgeDetectionCore.ExecuteClassicalContinuous(stepImg, width, height, in settings);
        stepRes.EdgeMask[(20 * width) + 19].Should().Be(255);
        stepRes.EdgeMask[(20 * width) + 20].Should().Be(0, "zero-crossing tie-breaking must emit single-pixel-wide contour");
    }

    [Fact]
    public void Degenerate1x1AndConstantBuffers_ShouldReturnZeroEdgesSafelyAcrossAllClassicalMethods()
    {
        foreach (var method in new[] { "Canny", "Sobel", "Scharr", "Laplacian" })
        {
            var op = CreateOp(new Dictionary<string, object?>
            {
                ["Method"] = method,
                ["Threshold1"] = 0.0,
                ["Threshold2"] = 255.0
            });
            EdgeDetectionCore.TryResolveParameters(op, out var settings, out _).Should().BeTrue();

            var res1x1 = EdgeDetectionCore.ExecuteClassicalUInt8(new byte[] { 128 }, 1, 1, in settings);
            res1x1.EdgePixelCount.Should().Be(0);

            var constant16u = Enumerable.Repeat((ushort)4096, 64).ToArray();
            var resConst = EdgeDetectionCore.ExecuteClassicalUInt16(constant16u, 8, 8, in settings);
            resConst.EdgePixelCount.Should().Be(0);
        }
    }

    private static Operator CreateOp(Dictionary<string, object?> parameters)
    {
        var op = new Operator("EdgeDetection", OperatorType.EdgeDetection, 0, 0);
        foreach (var (key, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), key, key, string.Empty, "any", value));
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
