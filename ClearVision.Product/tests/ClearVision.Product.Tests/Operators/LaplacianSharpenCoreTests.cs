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
public sealed class LaplacianSharpenCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareGenerationDependencies_SingleCnfRules_AndAuthoritativeImageContract()
    {
        var operatorClrType = typeof(LaplacianSharpenOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.0.3");
        meta.CategoryId.Should().Be(OperatorCategoryId.ImagePreprocessing);

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(LaplacianSharpenImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(LaplacianSharpenCore),
            typeof(LaplacianSharpenImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var paramRules = operatorClrType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        paramRules.GroupBy(r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(g => g.Count() == 1);
        paramRules.Select(r => r.Parameter)
            .Should().BeEquivalentTo("KernelSize", "Scale", "SharpenStrength");

        var outputRules = operatorClrType
            .GetCustomAttributes<OperatorOutputRuleAttribute>(inherit: false)
            .Select(r => r.Output)
            .ToArray();
        outputRules.Should().BeEquivalentTo(
            "Image", "KernelSize", "Scale", "SharpenStrength", "OutputMatType", "ColorPolicy");

        var contracts = OperatorImageContractResolver.Resolve(
            typeof(LaplacianSharpenOperator),
            OperatorType.LaplacianSharpen);
        contracts.Should().ContainSingle();

        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3);
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
        allowed.Should().HaveCount(6);
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == LaplacianSharpenCore.FailureCodeNonFiniteInput);

        var rejected = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected).ToArray();
        rejected.Should().HaveCount(2);
        rejected.Should().OnlyContain(v =>
            v.Depth == "CV_64F" &&
            v.FailureCode == LaplacianSharpenCore.FailureCodeDepthUnsupported);
    }

    [Fact]
    public void TryParseParameters_AndValidateParameters_ShouldEnforceStrictKernelSizeBoundsAndEvenNormalization()
    {
        var sut = new LaplacianSharpenOperator(NullLogger<LaplacianSharpenOperator>.Instance);

        (object RawValue, int ExpectedRaw, int ExpectedEffective)[] validCases =
        [
            (1, 1, 1),
            (2, 2, 3),
            (3, 3, 3),
            (4, 4, 5),
            (5, 5, 5),
            (6, 6, 7),
            (7, 7, 7),
            ((short)2, 2, 3),
            ((byte)6, 6, 7),
            (4L, 4, 5),
            (3u, 3, 3),
            (4.0, 4, 5),
            (6.0f, 6, 7),
            (2.0m, 2, 3),
            ("1", 1, 1),
            (" 4 ", 4, 5),
            ("6.0", 6, 7),
            (ParseJsonElement("2"), 2, 3),
            (ParseJsonElement("5.0"), 5, 5),
            (ParseJsonElement("\"6\""), 6, 7)
        ];

        foreach (var (rawValue, expectedRaw, expectedEffective) in validCases)
        {
            var op = CreateOperator(("KernelSize", rawValue, "int"));
            LaplacianSharpenCore.TryParseParameters(op, out var parsed, out var error)
                .Should().BeTrue($"KernelSize={rawValue} should parse cleanly: {error}");
            parsed.RawKernelSize.Should().Be(expectedRaw);
            parsed.EffectiveKernelSize.Should().Be(expectedEffective);
            (parsed.EffectiveKernelSize % 2).Should().Be(1);
            sut.ValidateParameters(op).IsValid.Should().BeTrue();
        }

        object[] invalidKernelSizes =
        [
            -3, -1, 0, 8, 9, 10, 11, 1000,
            1.5, 3.5, 4.25f, 5.1m,
            "0", "8", "9", "3.5", "1,000", "3,0", "NaN", "Infinity", "-Infinity", "∞", "-∞", "", "   ", "abc",
            true, false,
            ParseJsonElement("true"),
            ParseJsonElement("false"),
            ParseJsonElement("3.5"),
            ParseJsonElement("9"),
            ParseJsonElement("\"3,0\"")
        ];

        foreach (var badValue in invalidKernelSizes)
        {
            var op = CreateOperator(("KernelSize", badValue, "int"));
            LaplacianSharpenCore.TryParseParameters(op, out _, out var error)
                .Should().BeFalse($"KernelSize={badValue} must fail closed");
            error.Should().Contain("KernelSize");
            sut.ValidateParameters(op).IsValid.Should().BeFalse($"KernelSize={badValue} must fail ValidateParameters");
        }

        // 直接针对装箱非有限双精度/单精度值验证底层解析器（绕过 Parameter 的 JSON 序列化限制）
        foreach (object rawNonFinite in new object[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            LaplacianSharpenCore.TryParseRawInt(rawNonFinite, LaplacianSharpenCore.DefaultKernelSize, out _)
                .Should().BeFalse();
        }
    }

    [Fact]
    public void TryParseParameters_ShouldEnforceStrictInvariantCultureForScaleAndSharpenStrength()
    {
        var sut = new LaplacianSharpenOperator(NullLogger<LaplacianSharpenOperator>.Instance);

        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            // 切换到逗号小数点的欧洲区域性，确保严格使用 InvariantCulture 解析且拒绝逗号小数/千分位
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");

            var validOp = CreateOperator(
                ("KernelSize", "4", "int"),
                ("Scale", "1.5", "double"),
                ("SharpenStrength", "-0.0", "double"),
                ("Delta", "99.0", "double"));
            LaplacianSharpenCore.TryParseParameters(validOp, out var parsed, out var err)
                .Should().BeTrue(err);
            parsed.EffectiveKernelSize.Should().Be(5);
            parsed.Scale.Should().Be(1.5);
            parsed.SharpenStrength.Should().Be(0.0);
            BitConverter.DoubleToInt64Bits(parsed.SharpenStrength).Should().Be(BitConverter.DoubleToInt64Bits(0.0));
            parsed.IsIdentity.Should().BeTrue();
            sut.ValidateParameters(validOp).IsValid.Should().BeTrue();

            object[] invalidScales =
            [
                0.0, 0.099999, -1.0, 10.000001, 25.0,
                "0.05", "10.1", "1,5", "1,000", "NaN", "Infinity", "-Infinity", "∞", "-∞", "", "   ",
                true, false,
                ParseJsonElement("true"),
                ParseJsonElement("\"1,5\"")
            ];

            foreach (var badScale in invalidScales)
            {
                var op = CreateOperator(("Scale", badScale, "double"));
                LaplacianSharpenCore.TryParseParameters(op, out _, out var scaleError)
                    .Should().BeFalse($"Scale={badScale} must fail closed");
                scaleError.Should().Contain("Scale");
                sut.ValidateParameters(op).IsValid.Should().BeFalse();
            }

            object[] invalidStrengths =
            [
                -0.000001, -1.0, 5.000001, 10.0,
                "-0.1", "5.1", "1,2", "1,000", "NaN", "Infinity", "-Infinity", "∞", "-∞", "", "   ",
                true, false,
                ParseJsonElement("false"),
                ParseJsonElement("\"2,5\"")
            ];

            foreach (var badStrength in invalidStrengths)
            {
                var op = CreateOperator(("SharpenStrength", badStrength, "double"));
                LaplacianSharpenCore.TryParseParameters(op, out _, out var strengthError)
                    .Should().BeFalse($"SharpenStrength={badStrength} must fail closed");
                strengthError.Should().Contain("SharpenStrength");
                sut.ValidateParameters(op).IsValid.Should().BeFalse();
            }

            foreach (object rawNonFinite in new object[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                LaplacianSharpenCore.TryParseRawDouble(rawNonFinite, LaplacianSharpenCore.DefaultScale, out _)
                    .Should().BeFalse();
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void CreateLaplacianKernel2D_ShouldMatchOpenCvExactAnalyticalKernels_HaveZeroDcSum_AndFullD4Symmetry()
    {
        double[,] expectedK1 =
        {
            { 0,  1, 0 },
            { 1, -4, 1 },
            { 0,  1, 0 }
        };
        double[,] expectedK3 =
        {
            { 2,  0, 2 },
            { 0, -8, 0 },
            { 2,  0, 2 }
        };
        double[,] expectedK5 =
        {
            { 2,  4,   4,  4, 2 },
            { 4,  0,  -8,  0, 4 },
            { 4, -8, -24, -8, 4 },
            { 4,  0,  -8,  0, 4 },
            { 2,  4,   4,  4, 2 }
        };
        double[,] expectedK7 =
        {
            {  2,  8,  14,   16,  14,  8,  2 },
            {  8, 24,  24,   16,  24, 24,  8 },
            { 14, 24, -30,  -80, -30, 24, 14 },
            { 16, 16, -80, -160, -80, 16, 16 },
            { 14, 24, -30,  -80, -30, 24, 14 },
            {  8, 24,  24,   16,  24, 24,  8 },
            {  2,  8,  14,   16,  14,  8,  2 }
        };

        AssertKernelEquals(expectedK1, LaplacianSharpenCore.CreateLaplacianKernel2D(1, scale: 1.0));
        AssertKernelEquals(expectedK3, LaplacianSharpenCore.CreateLaplacianKernel2D(3, scale: 1.0));
        AssertKernelEquals(expectedK5, LaplacianSharpenCore.CreateLaplacianKernel2D(5, scale: 1.0));
        AssertKernelEquals(expectedK7, LaplacianSharpenCore.CreateLaplacianKernel2D(7, scale: 1.0));

        foreach (var ksize in new[] { 1, 3, 5, 7 })
        {
            var kernel = LaplacianSharpenCore.CreateLaplacianKernel2D(ksize, scale: 2.5);
            var n = kernel.GetLength(0);
            n.Should().Be(kernel.GetLength(1));

            var sum = 0.0;
            for (var r = 0; r < n; r++)
            {
                for (var c = 0; c < n; c++)
                {
                    sum += kernel[r, c];
                    kernel[r, c].Should().Be(kernel[c, r]);
                    kernel[r, c].Should().Be(kernel[n - 1 - r, c]);
                    kernel[r, c].Should().Be(kernel[r, n - 1 - c]);
                }
            }

            sum.Should().BeApproximately(0.0, 1e-12, $"ksize={ksize} Laplacian kernel must have zero DC gain");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    public void ComputeSignedLaplacianMap_OnAffineLinearPlane_ShouldBeIdenticallyZeroInInterior(int effectiveKernelSize)
    {
        const int width = 13;
        const int height = 11;
        var plane = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                plane[(y * width) + x] = (3.75 * x) - (2.25 * y) + 41.5;
            }
        }

        var lap = LaplacianSharpenCore.ComputeSignedLaplacianMap(plane, width, height, effectiveKernelSize, scale: 2.0);
        var radius = effectiveKernelSize == 1 ? 1 : effectiveKernelSize / 2;

        for (var y = radius; y < height - radius; y++)
        {
            for (var x = radius; x < width - radius; x++)
            {
                lap[(y * width) + x].Should().BeApproximately(
                    0.0,
                    1e-10,
                    $"interior second derivative of an affine plane must vanish at ({x},{y}) for ksize={effectiveKernelSize}");
            }
        }
    }

    [Fact]
    public void SignedResponse_StepEdge_ShouldEnhanceBrightSideAndUndershootDarkSideWithoutUnsignedZeroClipping()
    {
        // 构造一维水平阶跃图：左半侧 80（暗侧），右半侧 160（亮侧）
        const int width = 8;
        const int height = 5;
        var src8 = new byte[width * height];
        var src16 = new ushort[width * height];
        var src32 = new float[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width) + x;
                var isBright = x >= 4;
                src8[idx] = isBright ? (byte)160 : (byte)80;
                src16[idx] = isBright ? (ushort)40000 : (ushort)20000;
                src32[idx] = isBright ? 0.5f : -0.5f;
            }
        }

        var parameters = new LaplacianSharpenParameters(1, 1, Scale: 1.0, SharpenStrength: 0.5);

        LaplacianSharpenCore.TryApplyByte(src8, width, height, 1, parameters, out var dst8, out var err8)
            .Should().BeTrue(err8);
        // 暗侧紧邻阶跃处 x=3: lap = 160 - 80 = +80 > 0 => dst = 80 - 0.5 * 80 = 40 < 80（下冲变暗）
        // 亮侧紧邻阶跃处 x=4: lap = 80 - 160 = -80 < 0 => dst = 160 - 0.5 * (-80) = 200 > 160（上冲变亮）
        dst8[(2 * width) + 3].Should().Be(40);
        dst8[(2 * width) + 4].Should().Be(200);

        LaplacianSharpenCore.TryApplyUInt16(src16, width, height, 1, parameters, out var dst16, out var err16)
            .Should().BeTrue(err16);
        dst16[(2 * width) + 3].Should().Be(10000);
        dst16[(2 * width) + 4].Should().Be(50000);

        // CV_32F 允许负值域，绝不把负像素截断到 0
        LaplacianSharpenCore.TryApplyFloat32(src32, width, height, 1, parameters, out var dst32, out var err32)
            .Should().BeTrue(err32);
        dst32[(2 * width) + 3].Should().BeApproximately(-1.0f, 1e-6f);
        dst32[(2 * width) + 4].Should().BeApproximately(1.0f, 1e-6f);
    }

    [Fact]
    public void ConstantImages_AndZeroStrength_Across8U16U32F_1CAnd3C_ShouldRemainExact()
    {
        const int width = 7;
        const int height = 7;

        foreach (var channels in new[] { 1, 3 })
        {
            var len = width * height * channels;
            var const8 = Enumerable.Repeat((byte)83, len).ToArray();
            // 54321 在单精度 CV_32F 亮度转换 + ksize=7, scale=10, strength=5 下曾因 24 位尾数舍入产生 13 灰阶漂移；双精度核心下须 0 误差
            var const16 = Enumerable.Repeat((ushort)54321, len).ToArray();
            var const32 = Enumerable.Repeat(12345.25f, len).ToArray();

            foreach (var ksize in new[] { 1, 3, 5, 7 })
            {
                var extremeParams = new LaplacianSharpenParameters(ksize, ksize, Scale: 10.0, SharpenStrength: 5.0);

                LaplacianSharpenCore.TryApplyByte(const8, width, height, channels, extremeParams, out var out8, out _)
                    .Should().BeTrue();
                out8.Should().Equal(const8);

                LaplacianSharpenCore.TryApplyUInt16(const16, width, height, channels, extremeParams, out var out16, out _)
                    .Should().BeTrue();
                out16.Should().Equal(const16);

                LaplacianSharpenCore.TryApplyFloat32(const32, width, height, channels, extremeParams, out var out32, out _)
                    .Should().BeTrue();
                out32.Should().Equal(const32);
            }

            // SharpenStrength == 0 对任意纹理图像严格恒等直通
            var textured32 = Enumerable.Range(0, len).Select(i => (i * 1.37f) - 25.0f).ToArray();
            var zeroParams = new LaplacianSharpenParameters(4, 5, Scale: 8.5, SharpenStrength: 0.0);
            LaplacianSharpenCore.TryApplyFloat32(textured32, width, height, channels, zeroParams, out var id32, out _)
                .Should().BeTrue();
            id32.Should().Equal(textured32);
        }
    }

    [Fact]
    public void LuminanceBroadcast_ShouldEliminateFalseColorFringes_AndAvoidSubLsbQuantizationStaircaseNoise()
    {
        const int width = 7;
        const int height = 7;
        var bgr = new byte[width * height * 3];

        // 构造亚灰阶线性红通道斜坡：B=50, G=50, R=40+x => 连续浮点亮度 Y = 47.01 + 0.299*x（严格线性）
        // 旧版整数 BGR2GRAY 先量化为 [47,47,48,48,48,49,49]，在 factor=10 下会在恒定 B/G 通道伪造 ±10 阶梯振铃！
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = ((y * width) + x) * 3;
                bgr[idx] = 50;
                bgr[idx + 1] = 50;
                bgr[idx + 2] = (byte)(40 + x);
            }
        }

        var rampParams = new LaplacianSharpenParameters(1, 1, Scale: 2.0, SharpenStrength: 5.0);
        LaplacianSharpenCore.TryApplyByte(bgr, width, height, 3, rampParams, out var rampOut, out var rampErr)
            .Should().BeTrue(rampErr);

        for (var y = 1; y < height - 1; y++)
        {
            for (var x = 1; x < width - 1; x++)
            {
                var idx = ((y * width) + x) * 3;
                rampOut[idx].Should().Be(50, $"interior Blue at ({x},{y}) must have zero staircase ringing");
                rampOut[idx + 1].Should().Be(50, $"interior Green at ({x},{y}) must have zero staircase ringing");
                rampOut[idx + 2].Should().Be((byte)(40 + x), $"interior Red at ({x},{y}) must remain exact linear ramp");
            }
        }

        // 验证三通道阶跃边缘无伪彩：未饱和区域内 ΔB == ΔG == ΔR（等量亮度二阶导广播）
        var colorStep = new float[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = ((y * width) + x) * 3;
                if (x < 3)
                {
                    colorStep[idx] = 40f;
                    colorStep[idx + 1] = 90f;
                    colorStep[idx + 2] = 140f;
                }
                else
                {
                    colorStep[idx] = 110f;
                    colorStep[idx + 1] = 70f;
                    colorStep[idx + 2] = 200f;
                }
            }
        }

        var stepParams = new LaplacianSharpenParameters(3, 3, Scale: 1.0, SharpenStrength: 1.25);
        LaplacianSharpenCore.TryApplyFloat32(colorStep, width, height, 3, stepParams, out var stepOut, out var stepErr)
            .Should().BeTrue(stepErr);

        for (var i = 0; i < width * height; i++)
        {
            var idx = i * 3;
            var dB = stepOut[idx] - colorStep[idx];
            var dG = stepOut[idx + 1] - colorStep[idx + 1];
            var dR = stepOut[idx + 2] - colorStep[idx + 2];
            dB.Should().BeApproximately(dG, 1e-4f);
            dB.Should().BeApproximately(dR, 1e-4f);
        }
    }

    [Fact]
    public void Saturation_ShouldClampAndRoundToNearestEvenFor8UAnd16U()
    {
        LaplacianSharpenCore.SaturateToByte(-12.4).Should().Be(0);
        LaplacianSharpenCore.SaturateToByte(300.9).Should().Be(255);
        LaplacianSharpenCore.SaturateToByte(100.5).Should().Be(100);
        LaplacianSharpenCore.SaturateToByte(101.5).Should().Be(102);

        LaplacianSharpenCore.SaturateToUInt16(-0.1).Should().Be(0);
        LaplacianSharpenCore.SaturateToUInt16(70000.0).Should().Be(65535);
        LaplacianSharpenCore.SaturateToUInt16(2000.5).Should().Be(2000);
        LaplacianSharpenCore.SaturateToUInt16(2001.5).Should().Be(2002);

        // 峰值超出 255 / 低谷低于 0 的强锐化饱和裁剪验证
        byte[] extreme8 =
        [
            0,   0,   0,
            0, 255,   0,
            0,   0,   0
        ];
        var strong = new LaplacianSharpenParameters(1, 1, Scale: 2.0, SharpenStrength: 2.0);
        LaplacianSharpenCore.TryApplyByte(extreme8, 3, 3, 1, strong, out var sat8, out _)
            .Should().BeTrue();
        sat8[4].Should().Be(255);
        sat8[1].Should().Be(0);
    }

    [Fact]
    public void NonFiniteFloat32_AndUnsupportedLayouts_ShouldFailClosedWithCanonicalErrorCodes()
    {
        // 1. 图像位深与通道布局准入拦截
        LaplacianSharpenCore.IsSupportedImageLayout("CV_64F", 1, out var depthCode, out var depthErr)
            .Should().BeFalse();
        depthCode.Should().Be(LaplacianSharpenCore.FailureCodeDepthUnsupported);
        depthErr.Should().StartWith(LaplacianSharpenCore.FailureCodeDepthUnsupported);

        LaplacianSharpenCore.IsSupportedImageLayout("CV_16S", 3, out var s16Code, out _)
            .Should().BeFalse();
        s16Code.Should().Be(LaplacianSharpenCore.FailureCodeDepthUnsupported);

        foreach (var badChannels in new[] { 2, 4 })
        {
            LaplacianSharpenCore.IsSupportedImageLayout("CV_8U", badChannels, out var chCode, out var chErr)
                .Should().BeFalse();
            chCode.Should().Be(LaplacianSharpenCore.FailureCodeChannelsUnsupported);
            chErr.Should().StartWith(LaplacianSharpenCore.FailureCodeChannelsUnsupported);
        }

        // 2. CV_32F 输入含 NaN / +Inf / -Inf：无论 SharpenStrength > 0 还是 == 0 均必须以 IMAGE_NONFINITE_INPUT 拒绝
        foreach (var nonFinite in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            foreach (var strength in new[] { 0.0, 1.0 })
            {
                var p = new LaplacianSharpenParameters(3, 3, Scale: 1.0, SharpenStrength: strength);
                var buf = Enumerable.Repeat(1.0f, 3 * 3 * 3).ToArray();
                buf[17] = nonFinite;

                LaplacianSharpenCore.TryApplyFloat32(buf, 3, 3, 3, p, out var rejectedOut, out var inErr)
                    .Should().BeFalse($"nonFinite={nonFinite}, strength={strength} must be rejected");
                rejectedOut.Should().BeEmpty();
                inErr.Should().StartWith(LaplacianSharpenCore.FailureCodeNonFiniteInput);
            }
        }

        // 3. 有限大浮点数在强二阶导叠加后溢出 float.MaxValue：必须以 IMAGE_NONFINITE_OUTPUT 失败关闭
        float[] hugeFinite =
        [
            -1e38f, -1e38f, -1e38f,
            -1e38f,  1e38f, -1e38f,
            -1e38f, -1e38f, -1e38f
        ];
        var heavyParams = new LaplacianSharpenParameters(3, 3, Scale: 10.0, SharpenStrength: 5.0);
        LaplacianSharpenCore.TryApplyFloat32(hugeFinite, 3, 3, 1, heavyParams, out var overflowOut, out var outErr)
            .Should().BeFalse();
        overflowOut.Should().BeEmpty();
        outErr.Should().StartWith(LaplacianSharpenCore.FailureCodeNonFiniteOutput);
    }

    [Fact]
    public void Reflect101Index_AndTinyDimensions_ShouldHandleSinglePixelAndNarrowStripsCleanly()
    {
        LaplacianSharpenCore.Reflect101Index(-5, 1).Should().Be(0);
        LaplacianSharpenCore.Reflect101Index(7, 1).Should().Be(0);

        // 长度 4 序列 [0,1,2,3] 的 Reflect101 周期镜像：[3,2,1, 0,1,2,3, 2,1,0]
        int[] indices = [-3, -2, -1, 0, 1, 2, 3, 4, 5, 6];
        int[] expected = [3, 2, 1, 0, 1, 2, 3, 2, 1, 0];
        indices.Select(i => LaplacianSharpenCore.Reflect101Index(i, 4)).Should().Equal(expected);

        // 1x1 单像素图像在 ksize=7 下卷积自身镜像恒等于常数，锐化输出保持原值
        byte[] singlePixel3C = [12, 130, 245];
        var k7Params = new LaplacianSharpenParameters(6, 7, Scale: 5.0, SharpenStrength: 3.0);
        LaplacianSharpenCore.TryApplyByte(singlePixel3C, 1, 1, 3, k7Params, out var singleOut, out var err)
            .Should().BeTrue(err);
        singleOut.Should().Equal(singlePixel3C);
    }

    private static Operator CreateOperator(params (string Name, object? Value, string DataType)[] parameters)
    {
        var op = new Operator("LaplacianSharpen", OperatorType.LaplacianSharpen, 0, 0);
        foreach (var (name, value, dataType) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, dataType, value));
        }

        return op;
    }

    [Fact]
    public void TryParseParameters_WithDuplicateCaseConflictingParameters_ShouldFailClosed()
    {
        var op = new Operator("LaplacianDup", OperatorType.LaplacianSharpen, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "KernelSize", "KernelSize", string.Empty, "int", 3));
        op.AddParameter(new Parameter(Guid.NewGuid(), "kernelsize", "kernelsize", string.Empty, "int", 5));

        LaplacianSharpenCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("Duplicate");
    }

    private static JsonElement ParseJsonElement(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        return doc.RootElement.Clone();
    }

    private static void AssertKernelEquals(double[,] expected, double[,] actual)
    {
        actual.GetLength(0).Should().Be(expected.GetLength(0));
        actual.GetLength(1).Should().Be(expected.GetLength(1));

        for (var r = 0; r < expected.GetLength(0); r++)
        {
            for (var c = 0; c < expected.GetLength(1); c++)
            {
                actual[r, c].Should().BeApproximately(expected[r, c], 1e-12, $"mismatch at [{r},{c}]");
            }
        }
    }
}
