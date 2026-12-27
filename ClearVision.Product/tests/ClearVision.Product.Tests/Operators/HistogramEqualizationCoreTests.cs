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

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Preprocessing, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class HistogramEqualizationCoreTests
{
    [Fact]
    public void TryParseParameters_WithEmptyOperator_ShouldMatchDeclaredDefaults()
    {
        var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);

        var ok = HistogramEqualizationCore.TryParseParameters(op, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.Method.Should().Be(HistogramEqualizationMethod.Global);
        parsed.NormalizedMethod.Should().Be("Global");
        parsed.ClipLimit.Should().Be(2.0);
        parsed.TileGridSize.Should().Be(8);
        parsed.ApplyToEachChannel.Should().BeFalse();
    }

    [Theory]
    [InlineData("global", HistogramEqualizationMethod.Global, "Global")]
    [InlineData("Global", HistogramEqualizationMethod.Global, "Global")]
    [InlineData("  GLOBAL ", HistogramEqualizationMethod.Global, "Global")]
    [InlineData("clahe", HistogramEqualizationMethod.Clahe, "CLAHE")]
    [InlineData("CLAHE", HistogramEqualizationMethod.Clahe, "CLAHE")]
    [InlineData(" Clahe ", HistogramEqualizationMethod.Clahe, "CLAHE")]
    public void TryParseParameters_ShouldNormalizeMethodCaseInsensitively(
        string rawMethod,
        object expectedEnumObj,
        string expectedNormalized)
    {
        var expectedEnum = (HistogramEqualizationMethod)expectedEnumObj;
        var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Method", rawMethod, "enum"));

        var ok = HistogramEqualizationCore.TryParseParameters(op, out var parsed, out var error);

        ok.Should().BeTrue(error);
        parsed.Method.Should().Be(expectedEnum);
        parsed.NormalizedMethod.Should().Be(expectedNormalized);
    }

    [Theory]
    [InlineData("Method", "Adaptive")]
    [InlineData("Method", "")]
    [InlineData("Method", 123)]
    [InlineData("Method", true)]
    [InlineData("ClipLimit", -0.01)]
    [InlineData("ClipLimit", 100.01)]
    [InlineData("ClipLimit", "NaN")]
    [InlineData("ClipLimit", "∞")]
    [InlineData("ClipLimit", "-∞")]
    [InlineData("ClipLimit", "Infinity")]
    [InlineData("ClipLimit", "-Infinity")]
    [InlineData("ClipLimit", "2,5")]
    [InlineData("ClipLimit", "1,000")]
    [InlineData("ClipLimit", true)]
    [InlineData("TileGridSize", 0)]
    [InlineData("TileGridSize", -4)]
    [InlineData("TileGridSize", 65)]
    [InlineData("TileGridSize", 8.5)]
    [InlineData("TileGridSize", "8.5")]
    [InlineData("TileGridSize", "1,000")]
    [InlineData("TileGridSize", "NaN")]
    [InlineData("TileGridSize", true)]
    [InlineData("TileSize", 0)]
    [InlineData("TileSize", 65)]
    [InlineData("TileSize", "bad")]
    [InlineData("ApplyToEachChannel", "yes")]
    [InlineData("ApplyToEachChannel", 1)]
    [InlineData("ApplyToEachChannel", 0)]
    public void ValidateParameters_WithInvalidOrNonFiniteValues_ShouldReturnInvalidEvenInGlobalMode(
        string paramName,
        object invalidValue)
    {
        var sut = new HistogramEqualizationOperator(Substitute.For<ILogger<HistogramEqualizationOperator>>());
        var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), paramName, paramName, string.Empty, "string", invalidValue));

        var validation = sut.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void TryParseParameters_ShouldParseInvariantNumbersAndIntegralJsonUnderCommaCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var op = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Method", JsonSerializer.SerializeToElement("clahe"), "enum"));
            op.AddParameter(TestHelpers.CreateParameter("ClipLimit", JsonSerializer.SerializeToElement("12.75"), "double"));
            op.AddParameter(TestHelpers.CreateParameter("TileGridSize", JsonSerializer.SerializeToElement(16.0), "int"));
            op.AddParameter(TestHelpers.CreateParameter("ApplyToEachChannel", JsonSerializer.SerializeToElement("true"), "bool"));

            var ok = HistogramEqualizationCore.TryParseParameters(op, out var parsed, out var error);

            ok.Should().BeTrue(error);
            parsed.Method.Should().Be(HistogramEqualizationMethod.Clahe);
            parsed.ClipLimit.Should().BeApproximately(12.75, 1e-9);
            parsed.TileGridSize.Should().Be(16);
            parsed.ApplyToEachChannel.Should().BeTrue();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void TryResolveTileGridSize_ShouldRespectLegacyTileSizeFallbackAndExplicitOverride()
    {
        // 1. 仅传旧参数 TileSize=6
        var legacyOnly = new Operator("hist", OperatorType.HistogramEqualization, 0, 0);
        legacyOnly.AddParameter(TestHelpers.CreateParameter("TileSize", 6, "int"));
        HistogramEqualizationCore.TryResolveTileGridSize(legacyOnly, out var size1, out var err1).Should().BeTrue(err1);
        size1.Should().Be(6);

        // 2. 元数据默认种子 TileGridSize=8 + 旧参数 TileSize=4 -> 优先采用旧参数 4
        var seededWithLegacy = new OperatorFactory().CreateOperator(OperatorType.HistogramEqualization, "hist", 0, 0);
        seededWithLegacy.AddParameter(TestHelpers.CreateParameter("TileSize", 4, "int"));
        HistogramEqualizationCore.TryResolveTileGridSize(seededWithLegacy, out var size2, out var err2).Should().BeTrue(err2);
        size2.Should().Be(4);

        // 3. 显式自定义 TileGridSize=12 + 旧参数 TileSize=4 -> 优先采用新参数 12
        var customizedWithLegacy = new OperatorFactory().CreateOperator(OperatorType.HistogramEqualization, "hist", 0, 0);
        customizedWithLegacy.UpdateParameter("TileGridSize", 12);
        customizedWithLegacy.AddParameter(TestHelpers.CreateParameter("TileSize", 4, "int"));
        HistogramEqualizationCore.TryResolveTileGridSize(customizedWithLegacy, out var size3, out var err3).Should().BeTrue(err3);
        size3.Should().Be(12);

        // 4. 元数据默认种子 TileGridSize=8 + 越界旧参数 TileSize=0 -> 严格失败关闭
        var seededWithInvalidLegacy = new OperatorFactory().CreateOperator(OperatorType.HistogramEqualization, "hist", 0, 0);
        seededWithInvalidLegacy.AddParameter(TestHelpers.CreateParameter("TileSize", 0, "int"));
        HistogramEqualizationCore.TryResolveTileGridSize(seededWithInvalidLegacy, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("CV_8U", 1, "Global", false, "SingleChannel", "Gray", false)]
    [InlineData("CV_8U", 3, "Global", false, "ColorLuminanceYuv8U", "YUV", false)]
    [InlineData("CV_8U", 3, "CLAHE", false, "ColorLuminanceLab8U", "Lab", false)]
    [InlineData("CV_8U", 4, "CLAHE", false, "ColorLuminanceLab8U", "Lab", true)]
    [InlineData("CV_8U", 4, "Global", true, "PerColorChannel", "BGR", true)]
    [InlineData("CV_16U", 1, "Global", false, "SingleChannel", "Gray", false)]
    [InlineData("CV_16U", 3, "Global", false, "ColorLuminanceYCrCb16U", "YCrCb", false)]
    [InlineData("CV_16U", 4, "CLAHE", false, "ColorLuminanceYCrCb16U", "YCrCb", true)]
    [InlineData("CV_16U", 4, "CLAHE", true, "PerColorChannel", "BGR", true)]
    [InlineData("CV_32F", 1, "CLAHE", false, "SingleChannel", "Gray", false)]
    [InlineData("CV_32F", 3, "Global", false, "ColorLuminanceYCrCb32F", "YCrCb", false)]
    [InlineData("CV_32F", 4, "CLAHE", false, "ColorLuminanceYCrCb32F", "YCrCb", true)]
    public void TryBuildExecutionPlan_WithAdmittedCombinations_ShouldResolveExpectedRoute(
        string depth,
        int channels,
        string methodStr,
        bool applyEach,
        string expectedRouteName,
        string expectedLumaSpace,
        bool expectedPreserveAlpha)
    {
        HistogramEqualizationCore.TryNormalizeMethod(methodStr, out var method, out var norm).Should().BeTrue();
        var parameters = new HistogramEqualizationParameters(method, norm, 2.0, 8, applyEach);
        var expectedRoute = Enum.Parse<HistogramEqualizationRoute>(expectedRouteName);

        var ok = HistogramEqualizationCore.TryBuildExecutionPlan(parameters, depth, channels, out var plan, out var error);

        ok.Should().BeTrue(error);
        plan.Route.Should().Be(expectedRoute);
        plan.ResolvedLuminanceSpace.Should().Be(expectedLumaSpace);
        plan.PreserveAlpha.Should().Be(expectedPreserveAlpha);
        plan.OutputChannels.Should().Be(channels);
    }

    [Theory]
    [InlineData("CV_8S", 1)]
    [InlineData("CV_16S", 3)]
    [InlineData("CV_32S", 1)]
    [InlineData("CV_64F", 1)]
    [InlineData("CV_8U", 2)]
    [InlineData("CV_16U", 2)]
    [InlineData("CV_32F", 2)]
    [InlineData("CV_8U", 5)]
    public void TryBuildExecutionPlan_WithUnsupportedDepthOrChannelCount_ShouldFailClosed(string depth, int channels)
    {
        var parameters = new HistogramEqualizationParameters(HistogramEqualizationMethod.Global, "Global", 2.0, 8, false);

        var ok = HistogramEqualizationCore.TryBuildExecutionPlan(parameters, depth, channels, out _, out var error);

        ok.Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void OperatorMetadataAndImageContracts_ShouldCoverAll28VariantsWithZeroUnknown()
    {
        var opType = typeof(HistogramEqualizationOperator);

        var metaAttr = opType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false)!;
        metaAttr.Version.Should().Be("1.1.0");

        var providerAttr = opType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false)!;
        providerAttr.ProviderType.Should().Be(typeof(HistogramEqualizationImageContractProvider));

        var deps = opType.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        deps.Should().Contain(new[]
        {
            typeof(HistogramEqualizationCore),
            typeof(HistogramEqualizationImageContractProvider),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(ImageContractVariantFactory)
        });

        var metadata = new OperatorFactory().GetMetadata(OperatorType.HistogramEqualization)!;
        var contract = metadata.ImageInputContracts.Single();
        contract.InputPort.Should().Be("Image");
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.SupportedDepths.Should().BeEquivalentTo(["CV_8U", "CV_16U", "CV_32F"]);
        contract.SupportedChannels.Should().BeEquivalentTo([1, 3, 4]);
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Allowed).Should().Be(9);
        contract.Variants.Count(v => v.Admission == ImageContractAdmission.Rejected).Should().Be(19);
    }

    [Fact]
    public void EqualizeGlobal16U_WithNarrowBand2048GrayLevels_ShouldPreserveAll2048DistinctMonotonicLevelsWithout8BitTruncation()
    {
        // 构造 64x64 = 4096 像素的 16 位窄动态范围斜坡 [12000..14047]，共 2048 种精细灰阶（每级出现 2 次）。
        // 旧 8 位截断实现最多只能输出 <=256 种阶梯灰阶；全量程 65536 桶 CDF 必须完整保留全部 2048 种严格单调递增灰阶！
        const int distinctInputLevels = 2048;
        const ushort baseOffset = 12000;
        var src = new ushort[distinctInputLevels * 2];
        for (var i = 0; i < src.Length; i++)
        {
            src[i] = (ushort)(baseOffset + (i / 2));
        }

        var dst = HistogramEqualizationCore.EqualizeGlobal16U(src);

        dst.Min().Should().Be(0);
        dst.Max().Should().Be(ushort.MaxValue);

        var distinctOutputs = dst.Distinct().OrderBy(v => v).ToArray();
        distinctOutputs.Length.Should().Be(distinctInputLevels);
        distinctOutputs.Length.Should().BeGreaterThan(256);

        for (var k = 0; k < distinctInputLevels - 1; k++)
        {
            var levelLow = dst[k * 2];
            var levelHigh = dst[(k + 1) * 2];
            dst[(k * 2) + 1].Should().Be(levelLow);
            levelHigh.Should().BeGreaterThan(levelLow);
        }
    }

    [Fact]
    public void EqualizeClahe16U_WithFine16BitGradient_ShouldProduceMoreThan256DistinctGrayLevels()
    {
        const int width = 64;
        const int height = 64;
        var src = new ushort[width * height];
        for (var i = 0; i < src.Length; i++)
        {
            // 4096 种精细 16 位灰阶分布在 [18000..22095]
            src[i] = (ushort)(18000 + i);
        }

        var dst = HistogramEqualizationCore.EqualizeClahe16U(src, width, height, clipLimit: 4.0, tileGridSize: 4);

        var distinctCount = dst.Distinct().Count();
        distinctCount.Should().BeGreaterThan(750); // 991 >> 256，彻底消除 8 位 256 级阶梯截断
    }

    [Fact]
    public void FlatConstantImages_Across8U16U32FGlobalClaheAndColor_ShouldRemainIdentityWithoutCollapsingToZero()
    {
        // 1. 8U 常值 128
        var flat8 = Enumerable.Repeat((byte)128, 32 * 32).ToArray();
        HistogramEqualizationCore.EqualizeGlobal8U(flat8).Should().OnlyContain(v => v == 128);
        HistogramEqualizationCore.EqualizeClahe8U(flat8, 32, 32, 2.0, 8).Should().OnlyContain(v => v == 128);

        // 2. 16U 常值 42000
        var flat16 = Enumerable.Repeat((ushort)42000, 32 * 32).ToArray();
        HistogramEqualizationCore.EqualizeGlobal16U(flat16).Should().OnlyContain(v => v == 42000);
        HistogramEqualizationCore.EqualizeClahe16U(flat16, 32, 32, 2.0, 8).Should().OnlyContain(v => v == 42000);

        // 3. 32F 常值 0.6f 与扩展域常值 135.25f
        var flat32Unit = Enumerable.Repeat(0.6f, 32 * 32).ToArray();
        HistogramEqualizationCore.TryEqualizeGlobal32F(flat32Unit, out var out32Global, out var err1).Should().BeTrue(err1);
        out32Global.Should().OnlyContain(v => v == 0.6f);

        HistogramEqualizationCore.TryEqualizeClahe32F(flat32Unit, 32, 32, 2.0, 8, out var out32Clahe, out var err2).Should().BeTrue(err2);
        out32Clahe.Should().OnlyContain(v => v == 0.6f);

        var flat32Ext = Enumerable.Repeat(135.25f, 16 * 16).ToArray();
        HistogramEqualizationCore.TryEqualizeGlobal32F(flat32Ext, out var out32Ext, out var err3).Should().BeTrue(err3);
        out32Ext.Should().OnlyContain(v => v == 135.25f);

        // 4. 16UC4 与 32FC4 平坦彩色图保持原色与 Alpha 完全不变
        var pGlobal = new HistogramEqualizationParameters(HistogramEqualizationMethod.Global, "Global", 2.0, 4, ApplyToEachChannel: false);
        var b16 = Enumerable.Repeat((ushort)12000, 64).ToArray();
        var g16 = Enumerable.Repeat((ushort)28000, 64).ToArray();
        var r16 = Enumerable.Repeat((ushort)45000, 64).ToArray();
        var a16 = Enumerable.Repeat((ushort)51234, 64).ToArray();
        HistogramEqualizationCore.EqualizeColor16U(b16, g16, r16, a16, 8, 8, pGlobal, out var ob16, out var og16, out var or16, out var oa16);
        ob16.Should().Equal(b16);
        og16.Should().Equal(g16);
        or16.Should().Equal(r16);
        oa16.Should().Equal(a16);

        var b32 = Enumerable.Repeat(0.2f, 64).ToArray();
        var g32 = Enumerable.Repeat(0.5f, 64).ToArray();
        var r32 = Enumerable.Repeat(0.7f, 64).ToArray();
        var a32 = Enumerable.Repeat(0.85f, 64).ToArray();
        HistogramEqualizationCore.TryEqualizeColor32F(b32, g32, r32, a32, 8, 8, pGlobal, out var ob32, out var og32, out var or32, out var oa32, out var err4)
            .Should().BeTrue(err4);
        ob32.Should().Equal(b32);
        og32.Should().Equal(g32);
        or32.Should().Equal(r32);
        oa32.Should().Equal(a32);
    }

    [Fact]
    public void EqualizeGlobal8U_ShouldMatchExactUnbiasedCdfFormula()
    {
        // 输入：{ 10, 10, 50, 100, 200, 200, 200, 250 } -> total=8, minBin=10, cdfMin=2, denom=6
        // cdf(10)=2 -> 0
        // cdf(50)=3 -> round(1 * 255 / 6) = round(42.5) = 42
        // cdf(100)=4 -> round(2 * 255 / 6) = 85
        // cdf(200)=7 -> round(5 * 255 / 6) = round(212.5) = 212
        // cdf(250)=8 -> round(6 * 255 / 6) = 255
        byte[] src = [10, 10, 50, 100, 200, 200, 200, 250];

        var dst = HistogramEqualizationCore.EqualizeGlobal8U(src);

        dst.Should().Equal([0, 0, 42, 85, 212, 212, 212, 255]);
    }

    [Fact]
    public void EqualizeGlobalAndClahe32F_ShouldPreserveFineContinuityAndTargetDomains()
    {
        // 1. 常规 [0, 1] 窄带浮点图像 [0.42f, 0.48f] 含 1024 种严格递增浮点灰阶 -> 连续拉伸至 [0, 1] 且无 8 位量化阶梯
        var unitNarrow = new float[1024];
        for (var i = 0; i < unitNarrow.Length; i++)
        {
            unitNarrow[i] = 0.42f + (0.06f * i / (unitNarrow.Length - 1));
        }

        HistogramEqualizationCore.TryEqualizeGlobal32F(unitNarrow, out var eqUnit, out var err1).Should().BeTrue(err1);
        eqUnit[0].Should().BeApproximately(0.0f, 1e-4f);
        eqUnit[^1].Should().BeApproximately(1.0f, 1e-4f);
        eqUnit.Distinct().Count().Should().Be(1024);
        for (var i = 0; i < eqUnit.Length - 1; i++)
        {
            eqUnit[i + 1].Should().BeGreaterThan(eqUnit[i]);
        }

        // 2. 扩展物理值域 [-20.0f, 180.0f] -> 严格保值域均衡在 [-20.0f, 180.0f]，不被强制截断至 [0, 1]
        var extended = new float[32 * 32];
        for (var i = 0; i < extended.Length; i++)
        {
            var t = (float)i / (extended.Length - 1);
            extended[i] = -20.0f + (200.0f * (t * t));
        }

        HistogramEqualizationCore.TryEqualizeGlobal32F(extended, out var eqExtGlobal, out var err2).Should().BeTrue(err2);
        eqExtGlobal.Min().Should().BeApproximately(-20.0f, 1e-3f);
        eqExtGlobal.Max().Should().BeApproximately(180.0f, 1e-3f);

        HistogramEqualizationCore.TryEqualizeClahe32F(extended, 32, 32, clipLimit: 2.5, tileGridSize: 4, out var eqExtClahe, out var err3)
            .Should().BeTrue(err3);
        eqExtClahe.Should().OnlyContain(v => float.IsFinite(v) && v >= -20.0f && v <= 180.0f);
        eqExtClahe.Distinct().Count().Should().BeGreaterThan(300);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void Float32Kernels_WithNonFiniteValuesInGrayColorOrAlpha_ShouldFailClosed(float nonFinite)
    {
        var gray = Enumerable.Range(0, 16).Select(i => i / 16f).ToArray();
        gray[7] = nonFinite;

        HistogramEqualizationCore.TryEqualizeGlobal32F(gray, out _, out var errGlobal).Should().BeFalse();
        errGlobal.Should().Contain("non-finite");

        HistogramEqualizationCore.TryEqualizeClahe32F(gray, 4, 4, 2.0, 2, out _, out var errClahe).Should().BeFalse();
        errClahe.Should().Contain("non-finite");

        var cleanB = Enumerable.Range(0, 16).Select(i => 0.2f + (0.02f * i)).ToArray();
        var cleanG = Enumerable.Range(0, 16).Select(i => 0.3f + (0.02f * i)).ToArray();
        var cleanR = Enumerable.Range(0, 16).Select(i => 0.4f + (0.02f * i)).ToArray();
        var dirtyAlpha = Enumerable.Repeat(0.9f, 16).ToArray();
        dirtyAlpha[11] = nonFinite;

        var parameters = new HistogramEqualizationParameters(HistogramEqualizationMethod.Global, "Global", 2.0, 2, ApplyToEachChannel: false);
        HistogramEqualizationCore.TryEqualizeColor32F(
                cleanB, cleanG, cleanR, dirtyAlpha, 4, 4, parameters,
                out _, out _, out _, out _, out var errColor)
            .Should().BeFalse();
        errColor.Should().Contain("non-finite");
    }

    [Fact]
    public void EqualizeColor16UAnd32F_LuminanceMode_ShouldPreserveChrominanceFineLevelsAndExactAlpha()
    {
        const int width = 32;
        const int height = 16;
        const int pixelCount = width * height; // 512 pixels

        // 1. 16U BGRA：固定色度偏移 (dR=+3000, dB=-2400)，512 级精细窄带亮度 [22000..22511]，非均匀 Alpha
        var b16 = new ushort[pixelCount];
        var g16 = new ushort[pixelCount];
        var r16 = new ushort[pixelCount];
        var a16 = new ushort[pixelCount];
        const double dR16 = 3000.0;
        const double dB16 = -2400.0;

        for (var i = 0; i < pixelCount; i++)
        {
            double y = 22000 + i;
            var r = y + dR16;
            var b = y + dB16;
            var g = (y - (0.299 * r) - (0.114 * b)) / 0.587;
            b16[i] = (ushort)Math.Round(b);
            g16[i] = (ushort)Math.Round(g);
            r16[i] = (ushort)Math.Round(r);
            a16[i] = (ushort)(100 + (i * 123));
        }

        var paramsGlobal = new HistogramEqualizationParameters(HistogramEqualizationMethod.Global, "Global", 2.0, 4, ApplyToEachChannel: false);
        HistogramEqualizationCore.EqualizeColor16U(b16, g16, r16, a16, width, height, paramsGlobal, out var outB16, out var outG16, out var outR16, out var outA16);

        outA16.Should().NotBeNull();
        outA16!.Should().Equal(a16);

        var outLuma16 = new ushort[pixelCount];
        for (var i = 0; i < pixelCount; i++)
        {
            var yOut = (0.299 * outR16[i]) + (0.587 * outG16[i]) + (0.114 * outB16[i]);
            outLuma16[i] = (ushort)Math.Round(yOut);

            // 中间未达 [0, 65535] 色域裁剪边界的像素必须严格保持原始色度偏移 (dR, dB)
            if (yOut is > 5000.0 and < 60000.0)
            {
                Math.Abs((outR16[i] - yOut) - dR16).Should().BeLessThanOrEqualTo(2.0);
                Math.Abs((outB16[i] - yOut) - dB16).Should().BeLessThanOrEqualTo(2.0);
            }
        }

        outLuma16.Distinct().Count().Should().BeGreaterThan(400);

        // 2. 32F BGRA：固定色度偏移 (dR=+0.05, dB=-0.04)，窄带亮度 [0.35..0.55]，非均匀 Alpha
        var b32 = new float[pixelCount];
        var g32 = new float[pixelCount];
        var r32 = new float[pixelCount];
        var a32 = new float[pixelCount];
        const double dR32 = 0.05;
        const double dB32 = -0.04;

        for (var i = 0; i < pixelCount; i++)
        {
            var y = 0.35 + (0.20 * i / (pixelCount - 1));
            var r = y + dR32;
            var b = y + dB32;
            var g = (y - (0.299 * r) - (0.114 * b)) / 0.587;
            b32[i] = (float)b;
            g32[i] = (float)g;
            r32[i] = (float)r;
            a32[i] = 0.05f + (0.9f * i / pixelCount);
        }

        HistogramEqualizationCore.TryEqualizeColor32F(
                b32, g32, r32, a32, width, height, paramsGlobal,
                out var outB32, out var outG32, out var outR32, out var outA32, out var err32)
            .Should().BeTrue(err32);

        outA32.Should().NotBeNull();
        outA32!.Should().Equal(a32);

        for (var i = 60; i < pixelCount - 60; i++)
        {
            var yOut = (0.299 * outR32[i]) + (0.587 * outG32[i]) + (0.114 * outB32[i]);
            Math.Abs((outR32[i] - yOut) - dR32).Should().BeLessThan(1e-4);
            Math.Abs((outB32[i] - yOut) - dB32).Should().BeLessThan(1e-4);
        }
    }

    [Fact]
    public void EqualizeClahe8U_WithEdgeParameters_ZeroClipLimitSingleTileAndNonDivisibleSize_ShouldSucceedCleanly()
    {
        const int width = 19;
        const int height = 13;
        var src = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                src[(y * width) + x] = (byte)(x < width / 2 ? 20 + x : 180 + y);
            }
        }

        var unclipped = HistogramEqualizationCore.EqualizeClahe8U(src, width, height, clipLimit: 0.0, tileGridSize: 5);
        var singleTile = HistogramEqualizationCore.EqualizeClahe8U(src, width, height, clipLimit: 3.0, tileGridSize: 1);
        var denseTiles = HistogramEqualizationCore.EqualizeClahe8U(src, width, height, clipLimit: 2.0, tileGridSize: 32);

        unclipped.Should().HaveCount(src.Length);
        singleTile.Should().HaveCount(src.Length);
        denseTiles.Should().HaveCount(src.Length);
        denseTiles.Distinct().Count().Should().BeGreaterThan(5);
    }

    [Fact]
    public void TryParseParameters_WithPipeLabeledMethodAndDuplicateParameters_ShouldBehaveFailClosed()
    {
        var pipeOp = new Operator("hist_pipe", OperatorType.HistogramEqualization, 0, 0);
        pipeOp.AddParameter(TestHelpers.CreateParameter("Method", "CLAHE|CLAHE自适应", "enum"));
        HistogramEqualizationCore.TryParseParameters(pipeOp, out var parsed, out var err).Should().BeTrue(err);
        parsed.Method.Should().Be(HistogramEqualizationMethod.Clahe);

        var badPipeOp = new Operator("hist_bad_pipe", OperatorType.HistogramEqualization, 0, 0);
        badPipeOp.AddParameter(TestHelpers.CreateParameter("Method", "CLAHE|", "enum"));
        HistogramEqualizationCore.TryParseParameters(badPipeOp, out _, out _).Should().BeFalse();

        var dupOp = new Operator("hist_dup", OperatorType.HistogramEqualization, 0, 0);
        dupOp.AddParameter(TestHelpers.CreateParameter("Method", "Global", "enum"));
        dupOp.AddParameter(TestHelpers.CreateParameter("method", "CLAHE", "enum"));
        HistogramEqualizationCore.TryParseParameters(dupOp, out _, out var dupErr).Should().BeFalse();
        dupErr.Should().Contain("Duplicate");
    }
}
