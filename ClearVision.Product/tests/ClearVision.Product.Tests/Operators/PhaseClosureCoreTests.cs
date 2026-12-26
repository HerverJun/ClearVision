using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class PhaseClosureCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldKeepVersion101_BindPhaseClosureImageContractProvider_AndDeclareDependencies()
    {
        var operatorClrType = typeof(PhaseClosureOperator);

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("相位解缠绕");
        meta.CategoryId.Should().Be(OperatorCategoryId.Measurement);
        meta.Version.Should().Be("1.0.1");

        var contractAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(PhaseClosureImageContractProvider));

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .ToArray();
        dependencies.Should().Contain(
        [
            typeof(PhaseClosureCore),
            typeof(PhaseClosureImageContractProvider),
            typeof(ImageInputRuntimeContractEvaluator),
            typeof(ImageContractVariantFactory)
        ]);

        var metadata = new OperatorFactory().GetMetadata(OperatorType.PhaseClosure);
        metadata.Should().NotBeNull();
        metadata!.InputPorts.Select(p => p.Name)
            .Should().Equal("PhaseImage", "Wavelength", "UnwrapMethod", "QualityMap");
        metadata.OutputPorts.Select(p => p.Name)
            .Should().Equal("UnwrappedPhase", "Discontinuities", "Quality", "Image");

        metadata.ImageInputContracts.Select(c => c.InputPort)
            .Should().BeEquivalentTo("PhaseImage", "QualityMap");
        foreach (var contract in metadata.ImageInputContracts)
        {
            contract.SupportedDepths.Should().BeEquivalentTo("CV_8U", "CV_16U", "CV_32F", "CV_64F");
            contract.SupportedChannels.Should().Equal(1, 3);
            contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
            contract.Variants.Where(v => v.Admission == ImageContractAdmission.Rejected)
                .Should().OnlyContain(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED" && (v.Channels == 2 || v.Channels == 4));
        }
    }

    [Theory]
    [InlineData(null, PhaseClosureUnwrapMethod.Itoh, "itoh")]
    [InlineData("itoh", PhaseClosureUnwrapMethod.Itoh, "itoh")]
    [InlineData("  ITOH  ", PhaseClosureUnwrapMethod.Itoh, "itoh")]
    [InlineData("itoh|行列顺序积分", PhaseClosureUnwrapMethod.Itoh, "itoh")]
    [InlineData("quality", PhaseClosureUnwrapMethod.Quality, "quality")]
    [InlineData(" QUALITY | 质量图优先队列引导 ", PhaseClosureUnwrapMethod.Quality, "quality")]
    [InlineData("floodfill", PhaseClosureUnwrapMethod.FloodFill, "floodfill")]
    [InlineData("FloodFill|四邻域洪泛解缠", PhaseClosureUnwrapMethod.FloodFill, "floodfill")]
    [InlineData("dct_ls", PhaseClosureUnwrapMethod.DctLs, "dct_ls")]
    [InlineData("  DCT_LS  ", PhaseClosureUnwrapMethod.DctLs, "dct_ls")]
    [InlineData("dct_ls|DCT最小二乘解缠", PhaseClosureUnwrapMethod.DctLs, "dct_ls")]
    internal void TryParseUnwrapMethod_ShouldAcceptValidMethodsCaseInsensitively(
        string? raw,
        PhaseClosureUnwrapMethod expectedMethod,
        string expectedCanonical)
    {
        var ok = PhaseClosureCore.TryParseUnwrapMethod(raw, out var method, out var canonical, out var error);

        ok.Should().BeTrue(error);
        method.Should().Be(expectedMethod);
        canonical.Should().Be(expectedCanonical);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("|")]
    [InlineData("|itoh")]
    [InlineData("branch_cut")]
    [InlineData("goldstein")]
    [InlineData("min_norm")]
    [InlineData("0")]
    public void TryParseUnwrapMethod_ShouldRejectUnsupportedOrEmptyMethodStrings(string invalidMethod)
    {
        var ok = PhaseClosureCore.TryParseUnwrapMethod(invalidMethod, out _, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("UnwrapMethod");
    }

    [Fact]
    public void TryParseUnwrapMethod_ShouldRejectNonStringValues_AndAcceptJsonStringOrNull()
    {
        PhaseClosureCore.TryParseUnwrapMethod(true, out _, out _, out _).Should().BeFalse();
        PhaseClosureCore.TryParseUnwrapMethod(false, out _, out _, out _).Should().BeFalse();
        PhaseClosureCore.TryParseUnwrapMethod(1, out _, out _, out _).Should().BeFalse();
        PhaseClosureCore.TryParseUnwrapMethod(1.5, out _, out _, out _).Should().BeFalse();

        using var jsonDoc = JsonDocument.Parse("""{"ok":"QUALITY","nullVal":null,"num":2,"flag":true}""");
        var root = jsonDoc.RootElement;

        PhaseClosureCore.TryParseUnwrapMethod(root.GetProperty("ok"), out var m1, out var c1, out _)
            .Should().BeTrue();
        m1.Should().Be(PhaseClosureUnwrapMethod.Quality);
        c1.Should().Be("quality");

        PhaseClosureCore.TryParseUnwrapMethod(root.GetProperty("nullVal"), out var m2, out var c2, out _)
            .Should().BeTrue();
        m2.Should().Be(PhaseClosureUnwrapMethod.Itoh);
        c2.Should().Be("itoh");

        PhaseClosureCore.TryParseUnwrapMethod(root.GetProperty("num"), out _, out _, out _).Should().BeFalse();
        PhaseClosureCore.TryParseUnwrapMethod(root.GetProperty("flag"), out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryParseWavelength_ShouldUseInvariantCulture_RejectBoolThousandsAndNonFinite()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            PhaseClosureCore.TryParseWavelength(null, out var defaultWl, out _).Should().BeTrue();
            defaultWl.Should().Be(0.0);

            PhaseClosureCore.TryParseWavelength("632.8", out var heNe, out _).Should().BeTrue();
            heNe.Should().BeApproximately(632.8, 1e-12);

            PhaseClosureCore.TryParseWavelength(" -12.5 ", out var negativeWl, out _).Should().BeTrue();
            negativeWl.Should().BeApproximately(-12.5, 1e-12);

            PhaseClosureCore.TryParseWavelength(532f, out var greenWl, out _).Should().BeTrue();
            greenWl.Should().BeApproximately(532.0, 1e-12);

            PhaseClosureCore.TryParseWavelength(1064m, out var decimalWl, out _).Should().BeTrue();
            decimalWl.Should().BeApproximately(1064.0, 1e-12);

            // 拒绝德语逗号小数与千分位
            PhaseClosureCore.TryParseWavelength("632,8", out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength("1,000", out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength("1,000.5", out _, out _).Should().BeFalse();

            // 拒绝布尔值
            PhaseClosureCore.TryParseWavelength(true, out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength(false, out _, out _).Should().BeFalse();

            // 拒绝 NaN 与 ±Infinity
            PhaseClosureCore.TryParseWavelength(double.NaN, out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength(double.PositiveInfinity, out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength(double.NegativeInfinity, out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength(float.NaN, out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength(float.PositiveInfinity, out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength("NaN", out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength("Infinity", out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength("-Infinity", out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength("", out _, out _).Should().BeFalse();

            using var jsonDoc = JsonDocument.Parse("""{"num":532.5,"str":"632.8","comma":"632,8","flag":false,"nil":null}""");
            var root = jsonDoc.RootElement;
            PhaseClosureCore.TryParseWavelength(root.GetProperty("num"), out var jNum, out _).Should().BeTrue();
            jNum.Should().Be(532.5);
            PhaseClosureCore.TryParseWavelength(root.GetProperty("str"), out var jStr, out _).Should().BeTrue();
            jStr.Should().Be(632.8);
            PhaseClosureCore.TryParseWavelength(root.GetProperty("nil"), out var jNil, out _).Should().BeTrue();
            jNil.Should().Be(0.0);
            PhaseClosureCore.TryParseWavelength(root.GetProperty("comma"), out _, out _).Should().BeFalse();
            PhaseClosureCore.TryParseWavelength(root.GetProperty("flag"), out _, out _).Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void TryResolveSettings_ShouldFallbackToOperatorParameters_AndPreferConnectedPort()
    {
        var op = new Operator("PhaseClosure", OperatorType.PhaseClosure, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("UnwrapMethod", "quality", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Wavelength", "532.5", "double"));

        PhaseClosureCore.TryResolveSettings(op, inputs: null, out var fromParams, out var err1).Should().BeTrue(err1);
        fromParams.Method.Should().Be(PhaseClosureUnwrapMethod.Quality);
        fromParams.CanonicalMethod.Should().Be("quality");
        fromParams.Wavelength.Should().Be(532.5);

        // 输入端口优先覆盖回退参数（含大小写无关端口键）
        var overrideInputs = new Dictionary<string, object>
        {
            ["unwrapmethod"] = "FLOODFILL",
            ["wavelength"] = 632.8
        };
        PhaseClosureCore.TryResolveSettings(op, overrideInputs, out var fromPorts, out var err2).Should().BeTrue(err2);
        fromPorts.Method.Should().Be(PhaseClosureUnwrapMethod.FloodFill);
        fromPorts.CanonicalMethod.Should().Be("floodfill");
        fromPorts.Wavelength.Should().Be(632.8);

        // 未连入端口时，非法回退参数必须失败关闭
        var badOp = new Operator("PhaseClosure", OperatorType.PhaseClosure, 0, 0);
        badOp.AddParameter(TestHelpers.CreateParameter("UnwrapMethod", "branch_cut", "string"));
        PhaseClosureCore.TryResolveSettings(badOp, new Dictionary<string, object>(), out _, out var badErr)
            .Should().BeFalse();
        badErr.Should().Contain("UnwrapMethod");
    }

    [Theory]
    [InlineData("itoh", 0.0)]
    [InlineData("quality", 0.0)]
    [InlineData("floodfill", 0.0)]
    [InlineData("dct_ls", 0.0)]
    [InlineData("itoh", 632.8)]
    [InlineData("quality", 532.0)]
    [InlineData("floodfill", -10.0)]
    [InlineData("dct_ls", 632.8)]
    public void TryExecute_On2DRampAndSphericalDome_ShouldRecoverContinuousPhaseAndScaleWavelength(
        string methodText,
        double wavelength)
    {
        const int width = 36;
        const int height = 32;
        PhaseClosureCore.TryParseUnwrapMethod(methodText, out var method, out var canonical, out _).Should().BeTrue();
        var settings = new PhaseClosureSettings(method, canonical, wavelength);
        var expectedScale = wavelength > 0.0 ? wavelength / PhaseClosureCore.TwoPi : 1.0;

        // 1. 二维多条纹斜坡场
        var rampTrue = new double[width * height];
        var rampWrapped = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width) + x;
                var phi = -1.2 + (x * 0.24) + (y * 0.19);
                rampTrue[idx] = phi;
                rampWrapped[idx] = PhaseClosureCore.WrapToMinusPiToPi(phi);
            }
        }

        PhaseClosureCore.TryExecute(
                rampWrapped,
                width,
                height,
                settings,
                ReadOnlySpan<double>.Empty,
                out var rampResult,
                out var rampErr)
            .Should().BeTrue(rampErr);

        ComputeMaeAllowingGlobalOffset(rampResult.UnwrappedPhase, rampTrue, expectedScale)
            .Should().BeLessThan(1e-4);
        rampResult.Discontinuities.Should().OnlyContain(b => b == 0);
        rampResult.ResidueCount.Should().Be(0);
        // Quality 基于弧度域解缠相位计算，不随 Wavelength 纳米换算漂移
        rampResult.Quality.Should().BeApproximately(0.7855745, 1e-5);

        // 2. 二维球面/抛物面多条纹相位包
        var domeTrue = new double[width * height];
        var domeWrapped = new float[width * height];
        var cx = (width - 1) * 0.5;
        var cy = (height - 1) * 0.5;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width) + x;
                var dx = x - cx;
                var dy = y - cy;
                var phi = 0.035 * ((dx * dx) + (dy * dy));
                domeTrue[idx] = phi;
                domeWrapped[idx] = PhaseClosureCore.WrapToMinusPiToPi(phi);
            }
        }

        PhaseClosureCore.TryExecute(
                domeWrapped,
                width,
                height,
                settings,
                ReadOnlySpan<double>.Empty,
                out var domeResult,
                out var domeErr)
            .Should().BeTrue(domeErr);

        ComputeMaeAllowingGlobalOffset(domeResult.UnwrappedPhase, domeTrue, expectedScale)
            .Should().BeLessThan(1e-4);
        domeResult.Discontinuities.Should().OnlyContain(b => b == 0);
        domeResult.ResidueCount.Should().Be(0);
        double.IsFinite(domeResult.Quality).Should().BeTrue();
        domeResult.Quality.Should().BeInRange(0.0, 1.0);
    }

    [Fact]
    public void TryExecute_WithSyntheticResidues_ShouldReportResidueCountAndDctLsShouldOutperformItoh()
    {
        const int width = 48;
        const int height = 48;
        var truePhase = new double[width * height];
        var wrapped = new float[width * height];
        var weights = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width) + x;
                var phi = (x * 0.22) + (y * 0.16);
                truePhase[idx] = phi;
                wrapped[idx] = PhaseClosureCore.WrapToMinusPiToPi(phi);
                weights[idx] = 1.0;
            }
        }

        // 在第 0 行与内部引入两对人工相位扰动，形成精确的 2x2 闭合环路残差点（共 3 个残差点）：
        // 1) 首行 (16, 0) +2.0 / (17, 0) -2.0 -> 产生 1 个残差点，并触发 Itoh 首行误差沿右半幅全列传播
        // 2) 内部 (20, 20) +2.0 / (21, 20) -2.0 -> 产生一对正负共 2 个残差点
        void InjectPerturbation(int x, int y, double delta)
        {
            var idx = (y * width) + x;
            wrapped[idx] = PhaseClosureCore.WrapToMinusPiToPi(truePhase[idx] + delta);
            weights[idx] = 0.01;
        }

        InjectPerturbation(16, 0, +2.0);
        InjectPerturbation(17, 0, -2.0);
        InjectPerturbation(20, 20, +2.0);
        InjectPerturbation(21, 20, -2.0);

        PhaseClosureCore.CountResidues(wrapped, width, height).Should().Be(3);

        var itohSettings = new PhaseClosureSettings(PhaseClosureUnwrapMethod.Itoh, "itoh", 0.0);
        var dctSettings = new PhaseClosureSettings(PhaseClosureUnwrapMethod.DctLs, "dct_ls", 0.0);

        PhaseClosureCore.TryExecute(wrapped, width, height, itohSettings, ReadOnlySpan<double>.Empty, out var itohResult, out var itohErr)
            .Should().BeTrue(itohErr);
        PhaseClosureCore.TryExecute(wrapped, width, height, dctSettings, ReadOnlySpan<double>.Empty, out var dctResult, out var dctErr)
            .Should().BeTrue(dctErr);
        PhaseClosureCore.TryExecute(wrapped, width, height, dctSettings, weights, out var weightedDctResult, out var weightedErr)
            .Should().BeTrue(weightedErr);

        itohResult.ResidueCount.Should().Be(3);
        dctResult.ResidueCount.Should().Be(3);
        weightedDctResult.ResidueCount.Should().Be(3);
        dctResult.CanonicalMethod.Should().Be("dct_ls");
        dctResult.UnwrappedPhase.Should().OnlyContain(v => float.IsFinite(v));
        weightedDctResult.UnwrappedPhase.Should().OnlyContain(v => float.IsFinite(v));

        var itohMae = ComputeMaeAllowingGlobalOffset(itohResult.UnwrappedPhase, truePhase, scale: 1.0);
        var dctMae = ComputeMaeAllowingGlobalOffset(dctResult.UnwrappedPhase, truePhase, scale: 1.0);
        var weightedDctMae = ComputeMaeAllowingGlobalOffset(weightedDctResult.UnwrappedPhase, truePhase, scale: 1.0);

        itohMae.Should().BeGreaterThan(1.5, "path-integral Itoh propagates 2π error across the right half from row-0 residue");
        dctMae.Should().BeLessThan(0.50);
        dctMae.Should().BeLessThan(itohMae * 0.25);
        weightedDctMae.Should().BeLessThan(0.05);
        weightedDctMae.Should().BeLessThan(dctMae);
        dctResult.Quality.Should().BeGreaterThan(itohResult.Quality);

        // 验证 dct_ls 响应 CancellationToken 取消
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var act = () => PhaseClosureCore.DctLeastSquaresUnwrapRadians(wrapped, width, height, ReadOnlySpan<double>.Empty, cts.Token);
        act.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void QualityGuidedUnwrap_WithEqualQualityWeightsOnResidueField_ShouldBreakTiesDeterministically()
    {
        // 2x2 相位残差涡旋场：顺时针与逆时针路径到达右下角 idx=3 的解缠结果相差 2π，用于严格检验破平局确定性
        // idx=0:(0,0)=0.0, idx=1:(1,0)=+1.8, idx=2:(0,1)=-1.8, idx=3:(1,1)=+3.0
        // 等质量权重下：种子为最小线性索引 idx=0；邻域 idx=1 与 idx=2 同时入队且权重相同，
        // 复合优先级按线性索引升序先出队 idx=1，由 idx=1 解缠 idx=3: 1.8 + Wrap(3.0 - 1.8) = 3.0（若先出队 idx=2 则为 -1.8 + Wrap(3.0 - (-1.8)) = -3.283185）
        var wrapped = new[] { 0.0f, 1.8f, -1.8f, 3.0f };
        var equalWeights = new[] { 10.0, 10.0, 10.0, 10.0 };

        var baseline = PhaseClosureCore.QualityGuidedUnwrapRadians(wrapped, 2, 2, equalWeights);
        baseline[0].Should().BeApproximately(0.0, 1e-6);
        baseline[1].Should().BeApproximately(1.8, 1e-6);
        baseline[2].Should().BeApproximately(-1.8, 1e-6);
        baseline[3].Should().BeApproximately(3.0, 1e-5);

        for (var trial = 0; trial < 20; trial++)
        {
            var repeated = PhaseClosureCore.QualityGuidedUnwrapRadians(wrapped, 2, 2, equalWeights);
            repeated.Should().Equal(baseline);
        }

        // 若调高 idx=2 质量使路径改走 idx=2 -> idx=3，则 idx=3 确定性变为 ~ -3.283185
        var bottomPreferredWeights = new[] { 20.0, 5.0, 15.0, 1.0 };
        var redirected = PhaseClosureCore.QualityGuidedUnwrapRadians(wrapped, 2, 2, bottomPreferredWeights);
        redirected[3].Should().BeApproximately(3.0 - PhaseClosureCore.TwoPi, 1e-5);
    }

    [Fact]
    public void QualityGuidedAndFloodFill_ShouldFillDisconnectedUnvisitedIslandsWithoutLeavingNaN()
    {
        const int width = 11;
        const int height = 8;
        var wrapped = new float[width * height];
        var barrier = new bool[width * height];
        var qualityWeights = new double[width * height];

        // 第 x=5 列设为预访问隔离墙，将左右两侧完全分割为两个四邻域不连通孤岛
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width) + x;
                if (x == 5)
                {
                    barrier[idx] = true;
                    wrapped[idx] = 0f;
                    qualityWeights[idx] = 0.0;
                }
                else if (x < 5)
                {
                    wrapped[idx] = PhaseClosureCore.WrapToMinusPiToPi((x * 0.45) + (y * 0.35));
                    qualityWeights[idx] = 100.0;
                }
                else
                {
                    wrapped[idx] = PhaseClosureCore.WrapToMinusPiToPi(((x - 6) * 0.5) + (y * 0.4));
                    // 右侧孤岛内部令右下角质量最高（80.0），验证孤岛补填选取孤岛最高质量种子
                    qualityWeights[idx] = (x == width - 1 && y == height - 1) ? 80.0 : 20.0;
                }
            }
        }

        var qualityUnwrapped = PhaseClosureCore.QualityGuidedUnwrapRadians(wrapped, width, height, qualityWeights, barrier);
        var floodUnwrapped = PhaseClosureCore.FloodFillUnwrapRadians(wrapped, width, height, barrier);

        qualityUnwrapped.Should().OnlyContain(v => double.IsFinite(v));
        floodUnwrapped.Should().OnlyContain(v => double.IsFinite(v));

        // 验证左右两个孤岛各自的相对相位梯度均精确还原
        var rightAnchorIdx = (0 * width) + 6;
        for (var y = 0; y < height; y++)
        {
            for (var x = 6; x < width; x++)
            {
                var idx = (y * width) + x;
                var expectedDelta = ((x - 6) * 0.5) + (y * 0.4);
                (qualityUnwrapped[idx] - qualityUnwrapped[rightAnchorIdx]).Should().BeApproximately(expectedDelta, 1e-5);
                (floodUnwrapped[idx] - floodUnwrapped[rightAnchorIdx]).Should().BeApproximately(expectedDelta, 1e-5);
            }
        }
    }

    [Fact]
    public void DetectDiscontinuities_ShouldIgnoreSmoothWrapBoundaries_AndMarkTrueFaultLinesIncludingRowZero()
    {
        const int width = 12;
        const int height = 6;
        var wrapped = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var phi = (y * 0.05) + (x >= width / 2 ? Math.PI - 0.04 : 0.0);
                wrapped[(y * width) + x] = PhaseClosureCore.WrapToMinusPiToPi(phi);
            }
        }

        var mask = PhaseClosureCore.DetectDiscontinuities(wrapped, width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var expected = x == width / 2 ? (byte)255 : (byte)0;
                mask[(y * width) + x].Should().Be(expected);
            }
        }
    }

    [Fact]
    public void ComputeQualityScore_OnConstantZeroGradientAnd1x1AndHugePhase_ShouldNeverReturnNaN()
    {
        // 常值平坦场（零梯度，均值=0，标准差=0）
        var uniform = Enumerable.Repeat(1.75f, 32 * 32).ToArray();
        var uniformQuality = PhaseClosureCore.ComputeQualityScore((ReadOnlySpan<float>)uniform, 32, 32);
        double.IsFinite(uniformQuality).Should().BeTrue();
        uniformQuality.Should().Be(1.0);

        // 1x1 极小图
        PhaseClosureCore.ComputeQualityScore(new[] { -0.5 }, 1, 1).Should().Be(1.0);

        // 极大双精度梯度（1e200 量级：传统 dx*dx + dy*dy 或方差平方会直接上溢为 Infinity -> NaN）
        var extreme = new double[16];
        for (var i = 0; i < extreme.Length; i++)
        {
            extreme[i] = (i % 4) * 1e200;
        }

        var extremeQuality = PhaseClosureCore.ComputeQualityScore((ReadOnlySpan<double>)extreme, 4, 4);
        double.IsFinite(extremeQuality).Should().BeTrue();
        extremeQuality.Should().BeGreaterOrEqualTo(0.0).And.BeLessOrEqualTo(1.0);
    }

    [Fact]
    public void TryQuantizeToDisplayBytes_OnSubnormalZeroAndExtremeRanges_ShouldAvoidReciprocalOverflowAndNaN()
    {
        // 1. double 次正规极差 [1e-310, 1.5e-310, 2e-310]（255.0 / 1e-310 = +Infinity）
        var subnormalDoubles = new[] { 1e-310, 1.5e-310, 2e-310 };
        var quantizedDoubles = new byte[3];
        PhaseClosureCore.TryQuantizeToDisplayBytes(subnormalDoubles, quantizedDoubles, out var err1)
            .Should().BeTrue(err1);
        quantizedDoubles.Should().Equal(0, 128, 255);

        // 2. float 次正规极差 [1e-44f, 2e-44f] 与 [float.Epsilon, 2 * float.Epsilon]
        var subnormalFloats = new[] { 1e-44f, 2e-44f };
        var quantizedFloats = new byte[2];
        PhaseClosureCore.TryQuantizeToDisplayBytes(subnormalFloats, quantizedFloats, out var err2)
            .Should().BeTrue(err2);
        quantizedFloats.Should().Equal(0, 255);

        var epsilonFloats = new[] { float.Epsilon, 2f * float.Epsilon, 3f * float.Epsilon };
        var quantizedEps = new byte[3];
        PhaseClosureCore.TryQuantizeToDisplayBytes(epsilonFloats, quantizedEps, out var err3)
            .Should().BeTrue(err3);
        quantizedEps.Should().Equal(0, 128, 255);

        // 3. 常值零极差
        var flat = new[] { -2.25f, -2.25f, -2.25f, -2.25f };
        var quantizedFlat = new byte[4];
        PhaseClosureCore.TryQuantizeToDisplayBytes(flat, quantizedFlat, out var err4)
            .Should().BeTrue(err4);
        quantizedFlat.Should().Equal(0, 0, 0, 0);

        // 4. 异号极端双精度极差 [-1e308, 0.0, +1e308]（maxVal - minVal = +Infinity）
        var fullSpan = new[] { -1e308, 0.0, 1e308 };
        var quantizedFull = new byte[3];
        PhaseClosureCore.TryQuantizeToDisplayBytes(fullSpan, quantizedFull, out var err5)
            .Should().BeTrue(err5);
        quantizedFull.Should().Equal(0, 128, 255);

        // 5. 含 NaN / Infinity 严格拒绝
        var outBad = new byte[2];
        PhaseClosureCore.TryQuantizeToDisplayBytes(new[] { 0.0, double.NaN }, outBad, out _).Should().BeFalse();
        PhaseClosureCore.TryQuantizeToDisplayBytes(new[] { 0.0f, float.PositiveInfinity }, outBad, out _).Should().BeFalse();
    }

    [Fact]
    public void DepthPreparationLayoutAndOverflowGates_ShouldEnforceAllContracts()
    {
        // 8U / 16U / 32F / 64F (C1 & C3) 准备与 (-π, π] 折叠（含 -π 折叠至 +π）
        PhaseClosureCore.WrapToMinusPiToPi(-Math.PI).Should().BeApproximately((float)Math.PI, 1e-6f);
        PhaseClosureCore.TryPrepareWrappedPhaseFromBytes(new byte[] { 0, 128, 255 }, 3, 1, 1, out var w8, out _).Should().BeTrue();
        w8.Should().OnlyContain(v => float.IsFinite(v) && v > -(float)Math.PI && v <= (float)Math.PI);

        PhaseClosureCore.TryPrepareWrappedPhaseFromUInt16(new ushort[] { 0, 32768, 65535 }, 3, 1, 1, out var w16, out _).Should().BeTrue();
        w16.Should().OnlyContain(v => float.IsFinite(v) && v > -(float)Math.PI && v <= (float)Math.PI);

        PhaseClosureCore.TryPrepareWrappedPhaseFromSingle(new[] { 0.5f, 0.5f, 0.5f, 1.2f, 1.2f, 1.2f }, 2, 1, 3, out var w32C3, out _).Should().BeTrue();
        w32C3[0].Should().BeApproximately(0.5f, 1e-6f);
        w32C3[1].Should().BeApproximately(1.2f, 1e-6f);

        PhaseClosureCore.TryPrepareWrappedPhaseFromDouble(new[] { 0.5, 0.5, 0.5, 7.0, 7.0, 7.0 }, 2, 1, 3, out var w64C3, out _).Should().BeTrue();
        w64C3[0].Should().BeApproximately(0.5f, 1e-6f);
        w64C3[1].Should().BeApproximately(PhaseClosureCore.WrapToMinusPiToPi(7.0), 1e-6f);

        // 非有限像素拦截（C1 与 C3）
        PhaseClosureCore.TryPrepareWrappedPhaseFromSingle(new[] { 0f, float.NaN }, 2, 1, 1, out _, out _).Should().BeFalse();
        PhaseClosureCore.TryPrepareWrappedPhaseFromSingle(new[] { 0f, 0f, float.PositiveInfinity }, 1, 1, 3, out _, out _).Should().BeFalse();
        PhaseClosureCore.TryPrepareWrappedPhaseFromDouble(new[] { 0.0, double.NegativeInfinity }, 2, 1, 1, out _, out _).Should().BeFalse();
        PhaseClosureCore.TryPrepareWrappedPhaseFromDouble(new[] { 0.0, double.NaN, 0.0 }, 1, 1, 3, out _, out _).Should().BeFalse();

        // QualityMap 尺寸失配与非有限拦截
        PhaseClosureCore.TryPrepareQualityWeightsFromGrayscaleDoubles(new[] { 1.0, 2.0 }, 4, 4, 2, 1, out _, out var sizeErr)
            .Should().BeFalse();
        sizeErr.Should().Contain("QualityMap");

        PhaseClosureCore.TryPrepareQualityWeightsFromGrayscaleDoubles(new[] { 1.0, double.NaN, 1.0, 1.0 }, 2, 2, 2, 2, out _, out var qNanErr)
            .Should().BeFalse();
        qNanErr.Should().Contain("QualityMap");

        // 位深与通道二次兜底
        PhaseClosureCore.TryValidateImageLayout(8, 8, PhaseClosureCore.DepthCv32S, 1, "PhaseImage", out var depthErr).Should().BeFalse();
        depthErr.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");

        PhaseClosureCore.TryValidateImageLayout(8, 8, PhaseClosureCore.DepthCv8U, 2, "PhaseImage", out var chErr2).Should().BeFalse();
        chErr2.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        PhaseClosureCore.TryValidateImageLayout(8, 8, PhaseClosureCore.DepthCv32F, 4, "QualityMap", out var chErr4).Should().BeFalse();
        chErr4.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");

        // 超大 Wavelength 缩放回 CV_32F 溢出拦截
        var nonZeroUnwrapped = new[] { 0.0, 12.0, 25.0, 40.0 };
        PhaseClosureCore.TryScaleUnwrappedPhaseToFloat(nonZeroUnwrapped, 1e38, out _, out var overflowErr)
            .Should().BeFalse();
        overflowErr.Should().Contain("overflowed");
    }

    [Fact]
    public async Task Operator_InputKeyNormalizationAndMissingImageGuards_ShouldFailClosedWithoutOpenCv()
    {
        var sut = new PhaseClosureOperator(NullLogger<PhaseClosureOperator>.Instance);
        var op = new Operator("PhaseClosure", OperatorType.PhaseClosure, 0, 0);

        var missing = await sut.ExecuteAsync(op, new Dictionary<string, object>());
        missing.IsSuccess.Should().BeFalse();
        missing.ErrorMessage.Should().Contain("PhaseImage");

        var duplicateKeys = new Dictionary<string, object>
        {
            ["PhaseImage"] = "invalid1",
            ["phaseimage"] = "invalid2"
        };
        var duplicateResult = await sut.ExecuteAsync(op, duplicateKeys);
        duplicateResult.IsSuccess.Should().BeFalse();
        duplicateResult.ErrorMessage.Should().Contain("Ambiguous");

        var nonImage = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["phaseimage"] = "not_an_image"
        });
        nonImage.IsSuccess.Should().BeFalse();
        nonImage.ErrorMessage.Should().Contain("PhaseImage");
    }

    [Fact]
    public void ValidateParameters_ShouldMatchRuntimeFallbackValidationForInvalidOrDuplicateParams()
    {
        var sut = new PhaseClosureOperator(NullLogger<PhaseClosureOperator>.Instance);

        var defaultOp = new Operator("PhaseClosure", OperatorType.PhaseClosure, 0, 0);
        sut.ValidateParameters(defaultOp).IsValid.Should().BeTrue();

        var invalidMethodOp = new Operator("PhaseClosure", OperatorType.PhaseClosure, 0, 0);
        invalidMethodOp.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "UnwrapMethod", "UnwrapMethod", string.Empty, "string", "invalid-mode"));
        sut.ValidateParameters(invalidMethodOp).IsValid.Should().BeFalse();

        var invalidWavelengthOp = new Operator("PhaseClosure", OperatorType.PhaseClosure, 0, 0);
        invalidWavelengthOp.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "Wavelength", "Wavelength", string.Empty, "string", "NaN"));
        sut.ValidateParameters(invalidWavelengthOp).IsValid.Should().BeFalse();

        var boolWavelengthOp = new Operator("PhaseClosure", OperatorType.PhaseClosure, 0, 0);
        boolWavelengthOp.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "Wavelength", "Wavelength", string.Empty, "bool", true));
        sut.ValidateParameters(boolWavelengthOp).IsValid.Should().BeFalse();

        var duplicateOp = new Operator("PhaseClosure", OperatorType.PhaseClosure, 0, 0);
        duplicateOp.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "Wavelength", "Wavelength", string.Empty, "double", 1.0));
        duplicateOp.AddParameter(new ClearVision.Product.Core.ValueObjects.Parameter(Guid.NewGuid(), "wavelength", "wavelength", string.Empty, "double", 2.0));
        sut.ValidateParameters(duplicateOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void DctLsUnwrap_WithIllConditionedHighContrastQualityMap_ShouldNotReturnUnconvergedCorruptedRamp()
    {
        // Reproduces high-contrast 1D quality weights 10^(-6 * ((37*x)%127)/126) on a wrapped 0.5*x ramp:
        // when PCG does not converge within its iteration budget, it must fall back to the exact unweighted DCT solution
        // instead of silently returning an unconverged phase (~40.87 rad instead of 63.5 rad).
        const int width = 128;
        const int height = 1;
        var wrapped = new float[width];
        var quality = new double[width];
        var expected = new double[width];
        for (var x = 0; x < width; x++)
        {
            expected[x] = 0.5 * x;
            wrapped[x] = PhaseClosureCore.WrapToMinusPiToPi(expected[x]);
            quality[x] = Math.Pow(10.0, -6.0 * ((37 * x) % 127) / 126.0);
        }

        var unwrapped = PhaseClosureCore.DctLeastSquaresUnwrapRadians(wrapped, width, height, quality);
        var endpointSpan = unwrapped[width - 1] - unwrapped[0];
        endpointSpan.Should().BeApproximately(63.5, 1e-3);
    }

    [Fact]
    public void BuildGradientQualityMap_AcrossWrappedPhaseSeams_ShouldRemainUniformWithoutFalseLowQuality()
    {
        // 平滑线性相位斜坡（步长 0.6π/px，满足 |Δφ| < π 且多次跨 ±π 折返边界）
        const int width = 24;
        const int height = 16;
        const double slopeX = 0.6 * Math.PI;
        const double slopeY = 0.25 * Math.PI;

        var wrapped = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                wrapped[(y * width) + x] = PhaseClosureCore.WrapToMinusPiToPi((slopeX * x) + (slopeY * y));
            }
        }

        var quality = PhaseClosureCore.BuildGradientQualityMap(wrapped, width, height);

        // 内部像素的真实 Sobel 梯度应为恒定值：gx = 8 * slopeX, gy = 8 * slopeY
        var expectedMag = double.Hypot(8.0 * slopeX, 8.0 * slopeY);
        var expectedQuality = 1.0 / (1.0 + expectedMag);

        for (var y = 1; y < height - 1; y++)
        {
            for (var x = 1; x < width - 1; x++)
            {
                quality[(y * width) + x].Should().BeApproximately(expectedQuality, 1e-4);
            }
        }
    }

    [Fact]
    public void OperatorMetadata_ShouldExposeUnwrapMethodAndWavelengthParametersWithPortSatisfactionRules()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.PhaseClosure);
        metadata.Should().NotBeNull();
        metadata!.Parameters.Select(p => p.Name).Should().Contain("UnwrapMethod");
        metadata.Parameters.Select(p => p.Name).Should().Contain("Wavelength");

        var rulesByParam = metadata.ParameterConstraints.ToDictionary(c => c.Parameter, StringComparer.OrdinalIgnoreCase);
        rulesByParam["UnwrapMethod"].SatisfiedByInputPorts.Should().Contain("UnwrapMethod");
        rulesByParam["Wavelength"].SatisfiedByInputPorts.Should().Contain("Wavelength");
    }

    private static double ComputeMaeAllowingGlobalOffset(
        ReadOnlySpan<float> actual,
        ReadOnlySpan<double> expectedRadians,
        double scale)
    {
        var offset = actual[0] - (expectedRadians[0] * scale);
        var sumAbsError = 0.0;
        for (var i = 0; i < actual.Length; i++)
        {
            sumAbsError += Math.Abs((actual[i] - offset) - (expectedRadians[i] * scale));
        }

        return sumAbsError / actual.Length;
    }
}
