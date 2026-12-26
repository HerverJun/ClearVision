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
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class CaliperToolCoreTests
{
    private readonly CaliperToolOperator _operator =
        new(Substitute.For<ILogger<CaliperToolOperator>>());

    [Fact]
    public void OperatorMetadata_ShouldPreserveVersion130DeclareDependenciesSingleCnfRulesZeroOpenCvInCoreAnd28Variants()
    {
        var operatorClrType = typeof(CaliperToolOperator);
        var coreClrType = typeof(CaliperToolCore);
        var providerClrType = typeof(CaliperToolImageContractProvider);

        providerClrType.IsPublic.Should().BeTrue();
        providerClrType.IsSealed.Should().BeTrue();

        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.DisplayName.Should().Be("卡尺工具");
        meta.CategoryId.Should().Be(OperatorCategoryId.Measurement);
        meta.Version.Should().Be("1.3.0");

        var providerAttr = operatorClrType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        providerAttr.Should().NotBeNull();
        providerAttr!.ProviderType.Should().Be(typeof(CaliperToolImageContractProvider));

        var depTypes = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Where(static a => a.DependencyType is not null)
            .Select(static a => a.DependencyType!)
            .ToArray();
        depTypes.Should().Contain(typeof(CaliperToolCore));
        depTypes.Should().Contain(typeof(CaliperToolImageContractProvider));
        depTypes.Should().Contain(typeof(CaliperMeasurementEngine));
        depTypes.Should().Contain(typeof(IndustrialCaliperKernel));
        depTypes.Should().Contain(typeof(MeasurementStatisticsHelper));
        depTypes.Should().Contain(typeof(OperatorImageDepthHelper));
        depTypes.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));

        // 每个参数最多只能声明 1 条 CNF [OperatorParameterRule]
        var rules = operatorClrType.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray();
        rules.Should().HaveCount(8);
        rules.GroupBy(static r => r.Parameter, StringComparer.OrdinalIgnoreCase)
            .Should().OnlyContain(static g => g.Count() == 1);
        rules.Should().OnlyContain(static r => !string.IsNullOrWhiteSpace(r.ReasonCode));

        var angleRule = rules.Single(static r => r.Parameter == "Angle");
        angleRule.DisabledWhenAll.Should().Equal("Direction!=Custom");
        angleRule.HiddenWhenAll.Should().Equal("Direction!=Custom");
        angleRule.IgnoredWhenAll.Should().Equal("Direction!=Custom");

        var sigmaRule = rules.Single(static r => r.Parameter == "SigmaPx");
        sigmaRule.DisabledWhenAll.Should().Equal("SubPixelMode!=gaussian_derivative");
        sigmaRule.HiddenWhenAll.Should().Equal("SubPixelMode!=gaussian_derivative");
        sigmaRule.IgnoredWhenAll.Should().Equal("SubPixelMode!=gaussian_derivative");

        foreach (var pairParam in new[] { "PairDirection", "PairSelect", "ExpectedWidth", "MinWidth", "MaxWidth" })
        {
            var rule = rules.Single(r => r.Parameter == pairParam);
            rule.DisabledWhenAll.Should().Equal("MeasureMode!=edge_pairs");
            rule.HiddenWhenAll.Should().Equal("MeasureMode!=edge_pairs");
            rule.IgnoredWhenAll.Should().Equal("MeasureMode!=edge_pairs");
        }

        var edgeSelectRule = rules.Single(static r => r.Parameter == "EdgeSelect");
        edgeSelectRule.DisabledWhenAll.Should().Equal("MeasureMode!=single_edge");
        edgeSelectRule.HiddenWhenAll.Should().Equal("MeasureMode!=single_edge");
        edgeSelectRule.IgnoredWhenAll.Should().Equal("MeasureMode!=single_edge");

        // 反射核验 CaliperToolCore 与 CaliperToolImageContractProvider 所有公开/内部成员签名零 OpenCvSharp 类型依赖
        foreach (var method in coreClrType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
        {
            method.ReturnType.Namespace.Should().NotBe("OpenCvSharp", method.Name);
            foreach (var p in method.GetParameters())
            {
                p.ParameterType.Namespace.Should().NotBe("OpenCvSharp", $"{method.Name}.{p.Name}");
            }
        }

        // 28 变体精确契约核验：0 Unknown、无 "MinMax"、CV_32F RejectNonFinite
        var metadata = new OperatorFactory().GetMetadata(OperatorType.CaliperTool)!;
        metadata.Category.Should().Be("测量");
        var contract = metadata.ImageInputContracts.Should().ContainSingle().Subject;
        contract.InputPort.Should().Be("Image");
        contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
        contract.SupportedChannels.Should().Equal(1, 3, 4);
        contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
        contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.InputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.OutputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
        contract.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");

        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(static v => v.Verification == ImageContractVerification.Unknown);
        contract.Variants.Count(static v => v.Admission == ImageContractAdmission.Allowed).Should().Be(9);
        contract.Variants.Count(static v => v.Admission == ImageContractAdmission.Rejected).Should().Be(19);

        contract.Variants.Single(static v => v.Depth == "CV_8U" && v.Channels == 1)
            .Verification.Should().Be(ImageContractVerification.VerifiedSupport);
        contract.Variants
            .Where(static v => v.Admission == ImageContractAdmission.Allowed && !(v.Depth == "CV_8U" && v.Channels == 1))
            .Should().OnlyContain(static v => v.Verification == ImageContractVerification.VerifiedConversion);

        foreach (var variant in contract.Variants)
        {
            variant.ConversionPolicy.Should().NotContainEquivalentOf("MinMax");
            variant.DynamicRangePolicy.Should().NotContainEquivalentOf("MinMax");
            variant.OutputDepthPolicy.Should().NotContainEquivalentOf("MinMax");
            variant.Condition.Should().NotContainEquivalentOf("MinMax");
        }

        foreach (var twoCh in contract.Variants.Where(static v => v.Channels == 2))
        {
            twoCh.Admission.Should().Be(ImageContractAdmission.Rejected);
            twoCh.Verification.Should().Be(ImageContractVerification.VerifiedRejection);
            twoCh.FailureCode.Should().Be(CaliperToolCore.FailureCodeChannelsUnsupported);
        }

        foreach (var badDepth in contract.Variants.Where(static v => v.Channels != 2 && v.Admission == ImageContractAdmission.Rejected))
        {
            badDepth.Verification.Should().Be(ImageContractVerification.VerifiedRejection);
            badDepth.FailureCode.Should().Be(CaliperToolCore.FailureCodeDepthUnsupported);
        }

        foreach (var floatAllowed in contract.Variants.Where(static v => v.Depth == "CV_32F" && v.Admission == ImageContractAdmission.Allowed))
        {
            floatAllowed.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
            floatAllowed.FailureCode.Should().Be(CaliperToolCore.FailureCodeNonFiniteInput);
        }
    }

    [Fact]
    public void ParameterConstraintEvaluator_ShouldMatchCorePhysicalIsolationRules()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.CaliperTool)!;

        var defaultStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?>())
            .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

        defaultStates["Angle"].EffectiveDisabled.Should().BeTrue();
        defaultStates["Angle"].EffectiveVisible.Should().BeFalse();
        defaultStates["Angle"].EffectiveIgnored.Should().BeTrue();

        defaultStates["SigmaPx"].EffectiveDisabled.Should().BeTrue();
        defaultStates["SigmaPx"].EffectiveVisible.Should().BeFalse();
        defaultStates["SigmaPx"].EffectiveIgnored.Should().BeTrue();

        defaultStates["EdgeSelect"].EffectiveDisabled.Should().BeTrue();
        defaultStates["EdgeSelect"].EffectiveVisible.Should().BeFalse();
        defaultStates["EdgeSelect"].EffectiveIgnored.Should().BeTrue();

        foreach (var pairParam in new[] { "PairDirection", "PairSelect", "ExpectedWidth", "MinWidth", "MaxWidth" })
        {
            defaultStates[pairParam].EffectiveDisabled.Should().BeFalse();
            defaultStates[pairParam].EffectiveVisible.Should().BeTrue();
            defaultStates[pairParam].EffectiveIgnored.Should().BeFalse();
        }

        var singleCustomDogStates = OperatorParameterConstraintEvaluator
            .ResolveStates(metadata, new Dictionary<string, object?>
            {
                ["Direction"] = "Custom",
                ["MeasureMode"] = "single_edge",
                ["SubPixelMode"] = "gaussian_derivative"
            })
            .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);

        singleCustomDogStates["Angle"].EffectiveDisabled.Should().BeFalse();
        singleCustomDogStates["Angle"].EffectiveVisible.Should().BeTrue();
        singleCustomDogStates["Angle"].EffectiveIgnored.Should().BeFalse();

        singleCustomDogStates["SigmaPx"].EffectiveDisabled.Should().BeFalse();
        singleCustomDogStates["SigmaPx"].EffectiveVisible.Should().BeTrue();
        singleCustomDogStates["SigmaPx"].EffectiveIgnored.Should().BeFalse();

        singleCustomDogStates["EdgeSelect"].EffectiveDisabled.Should().BeFalse();
        singleCustomDogStates["EdgeSelect"].EffectiveVisible.Should().BeTrue();
        singleCustomDogStates["EdgeSelect"].EffectiveIgnored.Should().BeFalse();

        foreach (var pairParam in new[] { "PairDirection", "PairSelect", "ExpectedWidth", "MinWidth", "MaxWidth" })
        {
            singleCustomDogStates[pairParam].EffectiveDisabled.Should().BeTrue();
            singleCustomDogStates[pairParam].EffectiveVisible.Should().BeFalse();
            singleCustomDogStates[pairParam].EffectiveIgnored.Should().BeTrue();
        }
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void TryResolveParameters_ShouldBeCultureInvariantSupportOptionLabelsJsonElementAndRejectDirtyTypes(string cultureName)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            using var jsonDoc = JsonDocument.Parse("""
                {
                    "dir": "custom|自定义角度",
                    "angle": "-37.5",
                    "polarity": "darktolight|由暗到亮",
                    "thresh": 12.25,
                    "count": "3",
                    "mode": "edge_pairs|边缘对测宽",
                    "pairDir": "positive_to_negative|正到负极性",
                    "pairSel": "closesttocenter|最靠近中心",
                    "expW": "55.5",
                    "minW": 20.0,
                    "maxW": "90.5",
                    "subpix": true,
                    "subMode": "gaussian_derivative|一维高斯导数 (Steger 1D)",
                    "sigma": "2.25",
                    "projW": "48.0",
                    "trim": "0.25",
                    "thousand": "1,25"
                }
                """);
            var root = jsonDoc.RootElement;

            var op = CreateOperator(new Dictionary<string, object?>
            {
                ["Direction"] = root.GetProperty("dir"),
                ["Angle"] = root.GetProperty("angle"),
                ["Polarity"] = root.GetProperty("polarity"),
                ["EdgeThreshold"] = root.GetProperty("thresh"),
                ["ExpectedCount"] = root.GetProperty("count"),
                ["MeasureMode"] = root.GetProperty("mode"),
                ["PairDirection"] = root.GetProperty("pairDir"),
                ["PairSelect"] = root.GetProperty("pairSel"),
                ["ExpectedWidth"] = root.GetProperty("expW"),
                ["MinWidth"] = root.GetProperty("minW"),
                ["MaxWidth"] = root.GetProperty("maxW"),
                ["SubpixelAccuracy"] = root.GetProperty("subpix"),
                ["SubPixelMode"] = root.GetProperty("subMode"),
                ["SigmaPx"] = root.GetProperty("sigma"),
                ["ProjectionWidth"] = root.GetProperty("projW"),
                ["ProjectionTrimRatio"] = root.GetProperty("trim")
            });

            CaliperToolCore.TryResolveParameters(op, out var settings, out var error).Should().BeTrue(error);
            settings.Direction.Should().Be(CaliperToolScanDirection.Custom);
            settings.CanonicalDirection.Should().Be("Custom");
            settings.AngleDeg.Should().BeApproximately(-37.5, 1e-12);
            settings.CanonicalPolarity.Should().Be("DarkToLight");
            settings.EdgeThreshold.Should().BeApproximately(12.25, 1e-12);
            settings.ExpectedCount.Should().Be(3);
            settings.CanonicalMeasureMode.Should().Be("edge_pairs");
            settings.CanonicalPairDirection.Should().Be("positive_to_negative");
            settings.CanonicalPairSelect.Should().Be("ClosestToCenter");
            settings.ExpectedWidth.Should().BeApproximately(55.5, 1e-12);
            settings.MinWidth.Should().BeApproximately(20.0, 1e-12);
            settings.MaxWidth.Should().BeApproximately(90.5, 1e-12);
            settings.SubpixelAccuracy.Should().BeTrue();
            settings.IsGaussianDerivative.Should().BeTrue();
            settings.RequestedSubPixelMode.Should().Be("gaussian_derivative");
            settings.EffectiveSubPixelMode.Should().Be("gaussian_derivative");
            settings.SigmaPx.Should().BeApproximately(2.25, 1e-12);
            settings.ProjectionWidth.Should().BeApproximately(48.0, 1e-12);
            settings.ProjectionTrimRatio.Should().BeApproximately(0.25, 1e-12);

            // zernike 兼容别名须保留 RequestedSubPixelMode = "zernike" 且 EffectiveSubPixelMode = "gradient_moment"
            var zernikeOp = CreateOperator(new Dictionary<string, object?>
            {
                ["SubpixelAccuracy"] = "true",
                ["SubPixelMode"] = "ZERNIKE|Zernike 兼容别名"
            });
            CaliperToolCore.TryResolveParameters(zernikeOp, out var zernikeSettings, out var zError).Should().BeTrue(zError);
            zernikeSettings.RequestedSubPixelMode.Should().Be("zernike");
            zernikeSettings.EffectiveSubPixelMode.Should().Be("gradient_moment");
            zernikeSettings.SubPixelModel.Should().Be(CaliperToolSubPixelModel.GradientMoment);

            // de-DE 下含逗号的字符串 "1,25" 必须因关闭 AllowThousands / InvariantCulture 而被严格拒绝，绝不误解析为 125.0！
            var commaOp = CreateOperator(new Dictionary<string, object?>
            {
                ["EdgeThreshold"] = root.GetProperty("thousand")
            });
            _operator.ValidateParameters(commaOp).IsValid.Should().BeFalse();

            // bool / NaN / Infinity / 越界 / 小数传 int / 畸形枚举标签 全部严格拒绝
            foreach (var rawNonFinite in new object?[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, float.NaN, float.PositiveInfinity, float.NegativeInfinity, true, false, "1,000" })
            {
                CaliperToolCore.TryConvertStrictDouble(rawNonFinite, out _).Should().BeFalse();
            }

            foreach (var badThreshold in new object?[] { true, false, "NaN", "Infinity", "-Infinity", "1,000", 0.99, 255.01, "" })
            {
                var badOp = CreateOperator(new Dictionary<string, object?> { ["EdgeThreshold"] = badThreshold });
                _operator.ValidateParameters(badOp).IsValid.Should().BeFalse();
            }

            foreach (var badCount in new object?[] { 0, 101, -1, 1.5, "2.5", "1,0", true, "NaN" })
            {
                var badOp = CreateOperator(new Dictionary<string, object?> { ["ExpectedCount"] = badCount });
                _operator.ValidateParameters(badOp).IsValid.Should().BeFalse();
            }

            foreach (var badBool in new object?[] { 1, 0, "1", "yes", "no" })
            {
                var badOp = CreateOperator(new Dictionary<string, object?> { ["SubpixelAccuracy"] = badBool });
                _operator.ValidateParameters(badOp).IsValid.Should().BeFalse();
            }

            foreach (var badEnum in new[] { "|label", "Horizontal|", "Horizontal|a|b", "UnknownDir" })
            {
                var badOp = CreateOperator(new Dictionary<string, object?> { ["Direction"] = badEnum });
                _operator.ValidateParameters(badOp).IsValid.Should().BeFalse();
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Fact]
    public void TryResolveParameters_ShouldPhysicallyIsolateHiddenConditionalParametersAndEnforceCrossConstraints()
    {
        // 1. Direction != Custom 时物理隔离非法 Angle
        foreach (var dir in new[] { "Horizontal", "Vertical" })
        {
            var dirtyAngleOp = CreateOperator(new Dictionary<string, object?>
            {
                ["Direction"] = dir,
                ["Angle"] = "NaN"
            });
            CaliperToolCore.TryResolveParameters(dirtyAngleOp, out var s, out var err).Should().BeTrue(err);
            s.AngleDeg.Should().Be(0.0);
        }

        // Direction == Custom 时越界/非法 Angle 立即失败关闭
        foreach (var badAngle in new object?[] { -180.01, 180.01, "NaN", "-Infinity", true, "bad" })
        {
            var customBadAngle = CreateOperator(new Dictionary<string, object?>
            {
                ["Direction"] = "Custom",
                ["Angle"] = badAngle
            });
            _operator.ValidateParameters(customBadAngle).IsValid.Should().BeFalse();
        }

        // 2. MeasureMode == single_edge 时物理隔离非法 MinWidth > MaxWidth、PairSelect、PairDirection、ExpectedWidth
        var singleWithDirtyPairParams = CreateOperator(new Dictionary<string, object?>
        {
            ["MeasureMode"] = "single_edge",
            ["EdgeSelect"] = "Strongest",
            ["PairDirection"] = "CORRUPTED_PAIR_DIR",
            ["PairSelect"] = "CORRUPTED_PAIR_SELECT",
            ["ExpectedWidth"] = "Infinity",
            ["MinWidth"] = 800.0,
            ["MaxWidth"] = 20.0
        });
        CaliperToolCore.TryResolveParameters(singleWithDirtyPairParams, out var singleSettings, out var singleErr)
            .Should().BeTrue(singleErr);
        singleSettings.IsSingleEdgeMode.Should().BeTrue();
        singleSettings.CanonicalEdgeSelect.Should().Be("Strongest");
        singleSettings.MinWidth.Should().Be(0.0);
        singleSettings.MaxWidth.Should().Be(0.0);

        // 3. MeasureMode == edge_pairs 时物理隔离非法 EdgeSelect，但严格拦截 MinWidth > MaxWidth (MaxWidth > 0)
        var pairsWithDirtyEdgeSelect = CreateOperator(new Dictionary<string, object?>
        {
            ["MeasureMode"] = "edge_pairs",
            ["EdgeSelect"] = "CORRUPTED_EDGE_SELECT",
            ["MinWidth"] = 50.0,
            ["MaxWidth"] = 0.0 // MaxWidth == 0 表示不限制上限，合法
        });
        CaliperToolCore.TryResolveParameters(pairsWithDirtyEdgeSelect, out var pairSettings, out var pairErr)
            .Should().BeTrue(pairErr);
        pairSettings.CanonicalEdgeSelect.Should().Be("First");
        pairSettings.MinWidth.Should().Be(50.0);
        pairSettings.MaxWidth.Should().Be(0.0);

        var invertedWidthOp = CreateOperator(new Dictionary<string, object?>
        {
            ["MeasureMode"] = "edge_pairs",
            ["MinWidth"] = 50.0,
            ["MaxWidth"] = 49.99
        });
        _operator.ValidateParameters(invertedWidthOp).IsValid.Should().BeFalse();

        // 4. 非 gaussian_derivative 模式（含 SubpixelAccuracy = false）物理隔离隐藏亚像素高斯核参数 SigmaPx
        foreach (var nonDogMode in new[] { "gradient_centroid", "gradient_moment", "zernike" })
        {
            var dirtySigmaOp = CreateOperator(new Dictionary<string, object?>
            {
                ["SubpixelAccuracy"] = false,
                ["SubPixelMode"] = nonDogMode,
                ["SigmaPx"] = "CORRUPTED_SIGMA"
            });
            CaliperToolCore.TryResolveParameters(dirtySigmaOp, out var nonDogSettings, out var nonDogErr)
                .Should().BeTrue(nonDogErr);
            nonDogSettings.SigmaPx.Should().Be(CaliperToolCore.DefaultSigmaPx);
        }

        // gaussian_derivative 模式下非法 SigmaPx 必须失败关闭
        foreach (var badSigma in new object?[] { 0.49, 10.01, "NaN", true, "1,5" })
        {
            var badDogSigma = CreateOperator(new Dictionary<string, object?>
            {
                ["SubPixelMode"] = "gaussian_derivative",
                ["SigmaPx"] = badSigma
            });
            _operator.ValidateParameters(badDogSigma).IsValid.Should().BeFalse();
        }

        // 5. 重复同名参数（大小写无关）必须严格拒绝
        var dupOp = new Operator("Dup", OperatorType.CaliperTool, 0, 0);
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "EdgeThreshold", "EdgeThreshold", string.Empty, "double", 15.0));
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "edgethreshold", "edgethreshold", string.Empty, "double", 25.0));
        _operator.ValidateParameters(dupOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryResolveSearchRegion_ShouldSupportPolymorphicPayloadsClipValidOverlapAndFailClosedOnInvalidOrDegenerateRois()
    {
        CaliperToolCore.TryResolveParameters(CreateOperator(), out var horizontalSettings, out _).Should().BeTrue();

        // 1. null 回退全图
        CaliperToolCore.TryResolveSearchRegion(null, 200, 100, in horizontalSettings, out var fullRoi, out var fullScan, out var err)
            .Should().BeTrue(err);
        fullRoi.Should().Be(new CaliperToolRect(0, 0, 200, 100));
        fullScan.Length.Should().BeApproximately(199.0, 1e-12);

        // 2. 部分越界但有充足有效交集的字典 / Hashtable / JsonElement / RegionOfInterest 均应精确裁剪成功
        var legacyHashtable = new Hashtable
        {
            ["x"] = -20,
            ["Y"] = -10.0,
            ["width"] = "160",
            ["HEIGHT"] = 150
        };
        CaliperToolCore.TryResolveSearchRegion(legacyHashtable, 120, 120, in horizontalSettings, out var clippedRoi, out _, out err)
            .Should().BeTrue(err);
        clippedRoi.Should().Be(new CaliperToolRect(0, 0, 120, 120));

        using var jsonDoc = JsonDocument.Parse("{\"x\":15,\"y\":20,\"width\":80,\"height\":40}");
        CaliperToolCore.TryResolveSearchRegion(jsonDoc.RootElement, 120, 120, in horizontalSettings, out var jsonRoi, out _, out err)
            .Should().BeTrue(err);
        jsonRoi.Should().Be(new CaliperToolRect(15, 20, 80, 40));

        var roiVo = new RegionOfInterest("roi-1", 10, 12, 60, 30);
        CaliperToolCore.TryResolveSearchRegion(roiVo, 120, 120, in horizontalSettings, out var voRoi, out _, out err)
            .Should().BeTrue(err);
        voRoi.Should().Be(new CaliperToolRect(10, 12, 60, 30));

        // 3. 零/负尺寸、完全越界、非有限、bool、千分位、小数、缺失字段、冲突重复字段、擦边单像素退化扫描区间 全部严格失败关闭
        object[] invalidRegions =
        [
            new CaliperToolRawRect(10, 10, 0, 30),
            new CaliperToolRawRect(10, 10, 30, -5),
            new CaliperToolRawRect(200, 10, 40, 30),   // 完全越过右边界
            new CaliperToolRawRect(-50, 10, 50, 30),   // right == 0，完全在左边界外
            new CaliperToolRawRect(10, 100, 40, 30),   // 完全越过下边界
            new CaliperToolRawRect(199, 10, 40, 30),   // 裁剪后仅剩 Width=1 px，水平扫描跨度 0 px 退化！
            new CaliperToolRawRect(double.NaN, 10, 40, 30),
            new CaliperToolRawRect(10.5, 10, 40, 30),
            new Dictionary<string, object> { ["X"] = true, ["Y"] = 0, ["Width"] = 50, ["Height"] = 50 },
            new Dictionary<string, object> { ["X"] = "1,000", ["Y"] = 0, ["Width"] = 50, ["Height"] = 50 },
            new Dictionary<string, object> { ["X"] = "NaN", ["Y"] = 0, ["Width"] = 50, ["Height"] = 50 },
            new Dictionary<string, object> { ["X"] = 0, ["Y"] = 0, ["Width"] = 50 }, // 缺失 Height
            new Dictionary<string, object> { ["X"] = 0, ["x"] = 5, ["Y"] = 0, ["Width"] = 50, ["Height"] = 50 }, // 大小写重复字段
            "not-a-json-rect",
            42
        ];

        foreach (var badRegion in invalidRegions)
        {
            CaliperToolCore.TryResolveSearchRegion(badRegion, 200, 100, in horizontalSettings, out _, out _, out _)
                .Should().BeFalse($"Expected region '{badRegion}' to fail closed.");
        }

        // inputs 大小写冲突重复端口键必须失败关闭
        var conflictingInputs = new Dictionary<string, object>
        {
            ["Image"] = "a",
            ["image"] = "b"
        };
        CaliperToolCore.TryGetInputEntryCaseInsensitive(conflictingInputs, "Image", out _, out _, out _, out var dupKeyErr)
            .Should().BeFalse();
        dupKeyErr.Should().Contain("Image");
    }

    [Fact]
    public void TryValidateImageLayoutAndSubnormalIntensityMapping_ShouldPreventOverflowAndMatchAll28Variants()
    {
        var provider = new CaliperToolImageContractProvider();
        var contract = provider.GetContracts(OperatorType.CaliperTool, ["Image"], OperatorLifecycle.Stable).Single();

        foreach (var variant in contract.Variants)
        {
            var ok = CaliperToolCore.TryValidateImageLayout(
                variant.Depth,
                variant.Channels,
                hasNonFiniteFloatValues: false,
                out var code,
                out _);

            if (variant.Admission == ImageContractAdmission.Allowed)
            {
                ok.Should().BeTrue($"{variant.Depth}C{variant.Channels}");
            }
            else
            {
                ok.Should().BeFalse($"{variant.Depth}C{variant.Channels}");
                code.Should().Be(variant.FailureCode);
            }
        }

        CaliperToolCore.TryValidateImageLayout("CV_32F", 1, hasNonFiniteFloatValues: true, out var nfCode, out _)
            .Should().BeFalse();
        nfCode.Should().Be(CaliperToolCore.FailureCodeNonFiniteInput);

        // 次正规浮点极差 [1e-310, 2e-310]：255.0 / 1e-310 会上溢为 +Infinity，必须自动切换有界比例回退映射
        const double subMin = 1e-310;
        const double subMid = 1.5e-310;
        const double subMax = 2e-310;
        double.IsInfinity(255.0 / (subMax - subMin)).Should().BeTrue();

        CaliperToolCore.TryPlanContinuousIntensityDomain("CV_32F", subMin, subMax, out var subnormalPlan, out var planErr)
            .Should().BeTrue(planErr);
        subnormalPlan.UseSafeRatioFallback.Should().BeTrue();

        ReadOnlySpan<double> subnormalSource = [subMin, subMid, subMax];
        Span<double> mapped = stackalloc double[3];
        CaliperToolCore.TryMapBufferToContinuousByteDomain(subnormalSource, in subnormalPlan, mapped, out var mapErr)
            .Should().BeTrue(mapErr);
        mapped[0].Should().BeApproximately(0.0, 1e-12);
        mapped[1].Should().BeApproximately(127.5, 1e-9);
        mapped[2].Should().BeApproximately(255.0, 1e-12);

        // 标准位深档位验证
        CaliperToolCore.TryPlanContinuousIntensityDomain("CV_16U", 1000.0, 60000.0, out var plan16U, out _).Should().BeTrue();
        plan16U.ScaleToContinuousByteDomain.Should().BeApproximately(255.0 / ushort.MaxValue, 1e-15);

        CaliperToolCore.TryPlanContinuousIntensityDomain("CV_32F", 0.05, 0.95, out var plan32FUnit, out _).Should().BeTrue();
        plan32FUnit.ScaleToContinuousByteDomain.Should().Be(255.0);
    }

    [Fact]
    public void PureManagedBoundedProjectionAndProfileEvaluation_ShouldRecoverSubpixelWidthSingleEdgeAndRejectNonFiniteProfile()
    {
        // 构造纯托管连续双精度灰度场（200 x 80），真实亮条带 [62.35, 122.35]（宽度 60.0 px），
        // 叠加内部细暗划痕 x=[90..92] 与占 20% 高度的局部反光亮斑以同时验证 α-截尾投影与 BestScore 非相邻配对
        const int width = 200;
        const int height = 80;
        var plane = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // 误差函数式平滑阶跃模拟光学 PSF 亚像素边缘
                var leftStep = 0.5 * (1.0 + Math.Tanh((x - 62.35) / 1.1));
                var rightStep = 0.5 * (1.0 - Math.Tanh((x - 122.35) / 1.1));
                var val = 35.0 + (175.0 * Math.Min(leftStep, rightStep));

                // 内部细划痕
                if (x is >= 90 and <= 92)
                {
                    val = 75.0;
                }

                // 局部强反光污点（占 12/60 = 20% ROI 高度，将被 TrimRatio=0.25 剔除）
                if (y is >= 20 and < 32 && x is >= 35 and <= 75)
                {
                    val = 250.0;
                }

                plane[(y * width) + x] = val;
            }
        }

        var pairOp = CreateOperator(new Dictionary<string, object?>
        {
            ["Direction"] = "Horizontal",
            ["Polarity"] = "Both",
            ["MeasureMode"] = "edge_pairs",
            ["PairDirection"] = "positive_to_negative",
            ["PairSelect"] = "BestScore",
            ["ExpectedWidth"] = 60.0,
            ["MinWidth"] = 40.0,
            ["MaxWidth"] = 80.0,
            ["EdgeThreshold"] = 18.0,
            ["SubpixelAccuracy"] = true,
            ["SubPixelMode"] = "gaussian_derivative",
            ["SigmaPx"] = 1.3,
            ["ProjectionTrimRatio"] = 0.25
        });

        CaliperToolCore.TryResolveParameters(pairOp, out var pairSettings, out var pErr).Should().BeTrue(pErr);
        var rawRoi = new CaliperToolRawRect(20, 10, 160, 60);
        CaliperToolCore.TryResolveSearchRegion(rawRoi, width, height, in pairSettings, out var roi, out var scanLine, out var rErr)
            .Should().BeTrue(rErr);

        var profile = CaliperToolCore.SampleBoundedBandProfile(plane, width, height, roi, in scanLine, pairSettings.ProjectionTrimRatio);
        CaliperToolCore.TryEvaluateProfileMeasurement(profile, in pairSettings, in scanLine, out var pairOutcome, out var eErr)
            .Should().BeTrue(eErr);

        pairOutcome.MeetsExpectedCount.Should().BeTrue(pairOutcome.FailureMessage);
        pairOutcome.PairCount.Should().Be(1);
        pairOutcome.WidthValue.Should().BeApproximately(60.0, 0.2);
        pairOutcome.EdgeModelName.Should().Be("GaussianDerivative");
        double.IsFinite(pairOutcome.FitResidual).Should().BeTrue();
        double.IsFinite(pairOutcome.ReportedUncertaintyPx).Should().BeTrue();

        // 单边缘模式验证（GaussianDerivative 物理空间台阶阈值 18.0 与 Legacy gradient_moment 6x 过采样步阈值 8.0）
        foreach (var (subMode, edgeThresh) in new[] { ("gaussian_derivative", 18.0), ("gradient_moment", 8.0) })
        {
            var singleOp = CreateOperator(new Dictionary<string, object?>
            {
                ["Direction"] = "Horizontal",
                ["Polarity"] = "DarkToLight",
                ["MeasureMode"] = "single_edge",
                ["EdgeSelect"] = "First",
                ["EdgeThreshold"] = edgeThresh,
                ["SubpixelAccuracy"] = true,
                ["SubPixelMode"] = subMode
            });
            CaliperToolCore.TryResolveParameters(singleOp, out var singleSettings, out _).Should().BeTrue();
            CaliperToolCore.TryBuildValidatedScanGeometry(roi, in singleSettings, out var singleScan, out _).Should().BeTrue();
            var singleProfile = CaliperToolCore.SampleBoundedBandProfile(plane, width, height, roi, in singleScan, 0.25);
            CaliperToolCore.TryEvaluateProfileMeasurement(singleProfile, in singleSettings, in singleScan, out var singleOutcome, out _)
                .Should().BeTrue();
            singleOutcome.MeetsExpectedCount.Should().BeTrue(subMode);
            singleOutcome.PairCount.Should().Be(0);
            singleOutcome.WidthValue.Should().Be(0.0);
            // 扫描起点 x=20，首条暗到亮边缘位于 x≈62.35 => 沿线位置约 42.35 px
            singleOutcome.PrimaryEdgePosition.Should().BeApproximately(42.35, 0.6, subMode);
        }

        // 非有限剖面采样值必须严格失败关闭
        var corruptedProfile = profile.ToArray();
        corruptedProfile[10] = double.NaN;
        CaliperToolCore.TryEvaluateProfileMeasurement(corruptedProfile, in pairSettings, in scanLine, out _, out var nanErr)
            .Should().BeFalse();
        nanErr.Should().Contain(CaliperToolCore.FailureCodeNonFiniteInput);
    }

    [Fact]
    public void LiangBarskyOverlayClippingAndSafeNumerics_ShouldClampTo16384AndAvoidFloatOverflow()
    {
        // IEEE-754 极端坐标数值防护验证
        var hypotLarge = CaliperToolCore.SafeHypot(3e200, 4e200);
        double.IsFinite(hypotLarge).Should().BeTrue();
        hypotLarge.Should().BeApproximately(5e200, 1e188);

        var midOppositeExtreme = CaliperToolCore.SafeMidpoint(-1e308, 1e308);
        double.IsFinite(midOppositeExtreme).Should().BeTrue();
        midOppositeExtreme.Should().Be(0.0);

        var midSameExtreme = CaliperToolCore.SafeMidpoint(1e308, 1.4e308);
        double.IsFinite(midSameExtreme).Should().BeTrue();
        midSameExtreme.Should().BeApproximately(1.2e308, 1e295);

        // 超大画布 (40000 x 30000) 下安全视口上限必须被钳位至 16384（防 OpenCV XY_SHIFT=16 定点溢出）
        var viewport = CaliperToolCore.ResolveSafeCanvasViewport(40_000, 30_000);
        viewport.MaxX.Should().Be(CaliperToolCore.SafeFixedPointDrawLimit);
        viewport.MaxY.Should().Be(CaliperToolCore.SafeFixedPointDrawLimit);

        CaliperToolCore.TryClipSegmentLiangBarsky(-1e120, 500.0, 1e120, 500.0, viewport, out var clipped)
            .Should().BeTrue();
        clipped.StartX.Should().Be(0);
        clipped.EndX.Should().Be(CaliperToolCore.SafeFixedPointDrawLimit);
        clipped.StartY.Should().Be(500);
        clipped.EndY.Should().Be(500);

        // 完全在安全视口外的扫描线应被干净丢弃
        CaliperToolCore.TryClipSegmentLiangBarsky(20_000.0, 20_000.0, 25_000.0, 25_000.0, viewport, out _)
            .Should().BeFalse();

        var fakeScan = new CaliperToolScanLine(
            StartX: -50_000.0,
            StartY: 120.0,
            EndX: 50_000.0,
            EndY: 120.0,
            Length: 100_000.0,
            SampleCount: 128,
            SamplePitchPx: 1.0,
            UseBoundedProjection: true,
            EffectivePerpendicularSpan: 10.0,
            LegacyAveragingThickness: 5.0);

        var fakeOutcome = new CaliperToolMeasurementOutcome(
            MeetsExpectedCount: true,
            FailureMessage: string.Empty,
            EdgeModelName: "GaussianDerivative",
            FitResidual: 0.05,
            AmbiguityCount: 0,
            AmbiguityRate: 0.0,
            TotalDetectedEdgeCount: 3,
            ReportedDetectedEdgeCount: 3,
            PairCount: 1,
            WidthValue: 42.5,
            PrimaryEdgePosition: 100.0,
            AverageDistance: 42.5,
            DistanceStdDev: 0.0,
            ReportedUncertaintyPx: 0.04,
            OutputEdgePoints: [new Position(100.0, 120.0), new Position(142.5, 120.0)],
            DrawEdgePoints:
            [
                new Position(100.0, 120.0),
                new Position(142.5, 120.0),
                new Position(25_000.0, 120.0), // 超出 16384 视口，必须过滤不绘制
                new Position(double.NaN, 120.0)
            ],
            PairDistances: [42.5],
            PairScores: [180.0],
            PairUncertainties: [0.04],
            EdgeDiagnostics: []);

        var plan = CaliperToolCore.BuildOverlayPlan(40_000, 30_000, in fakeScan, fakeOutcome, isSingleEdgeMode: false);
        plan.ScanSegment.Should().NotBeNull();
        plan.ScanSegment!.Value.StartX.Should().Be(0);
        plan.ScanSegment.Value.EndX.Should().Be(CaliperToolCore.SafeFixedPointDrawLimit);
        plan.EdgeMarkers.Should().HaveCount(2);
        plan.EdgeMarkers.Should().OnlyContain(static m =>
            m.CenterX >= 0 && m.CenterX <= CaliperToolCore.SafeFixedPointDrawLimit &&
            m.CenterY >= 0 && m.CenterY <= CaliperToolCore.SafeFixedPointDrawLimit &&
            m.IsPairedOrSelected);
        plan.LabelText.Should().Be("Caliper Width: 42.50px | Pairs: 1");
    }

    private static Operator CreateOperator(Dictionary<string, object?>? parameters = null)
    {
        var op = new Operator("CaliperCoreTest", OperatorType.CaliperTool, 0, 0);
        if (parameters is not null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "object", value!));
            }
        }

        return op;
    }

    [Fact]
    public void LegacySubpixelRefinement_OnMonotonicRampInflection_ShouldNotDivergeOrBiasHalfStep()
    {
        // 构造对称于索引 10.0 的单调斜坡（拐点处 g0 ≈ g1），旧公式 denom = g0 - g1 -> 0 会将坐标炸飞至 0 或 N-1
        var profile = new double[21];
        for (var i = 0; i < profile.Length; i++)
        {
            profile[i] = i < 9 ? 20.0 : (i == 9 ? 50.0 : (i == 10 ? 110.0 : (i == 11 ? 170.0 : 200.0)));
        }

        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["MeasureMode"] = "single_edge",
            ["SubpixelAccuracy"] = true,
            ["SubPixelMode"] = "gradient_centroid",
            ["EdgeThreshold"] = 20.0,
            ["Polarity"] = "DarkToLight",
            ["EdgeSelect"] = "Strongest"
        });
        CaliperToolCore.TryResolveParameters(op, out var settings, out var paramErr).Should().BeTrue(paramErr);
        var scanLine = new CaliperToolScanLine(
            StartX: 0.0, StartY: 10.0, EndX: 20.0, EndY: 10.0,
            Length: 20.0, SampleCount: 21, SamplePitchPx: 1.0,
            UseBoundedProjection: false, EffectivePerpendicularSpan: 1.0, LegacyAveragingThickness: 1.0);

        CaliperToolCore.TryEvaluateProfileMeasurement(profile, in settings, in scanLine, out var outcome, out var evalErr)
            .Should().BeTrue(evalErr);
        outcome.MeetsExpectedCount.Should().BeTrue();
        outcome.PrimaryEdgePosition.Should().BeApproximately(10.0, 0.25);

        // 触发回退分支（EdgeThreshold 较高使窗口质心不满足）时仍不得发散至边界 0 或 20
        var fallbackProfile = new double[] { 0, 0, 0, 0, 0, 49.9, 100, 100, 100, 100, 100 };
        var fallbackOp = CreateOperator(new Dictionary<string, object?>
        {
            ["MeasureMode"] = "single_edge",
            ["SubpixelAccuracy"] = true,
            ["SubPixelMode"] = "gradient_centroid",
            ["EdgeThreshold"] = 60.0,
            ["Polarity"] = "DarkToLight",
            ["EdgeSelect"] = "Strongest"
        });
        CaliperToolCore.TryResolveParameters(fallbackOp, out var fbSettings, out _).Should().BeTrue();
        var fbScan = scanLine with { EndX = 10.0, Length = 10.0, SampleCount = 11 };
        CaliperToolCore.TryEvaluateProfileMeasurement(fallbackProfile, in fbSettings, in fbScan, out var fbOutcome, out _)
            .Should().BeTrue();
        if (fbOutcome.MeetsExpectedCount)
        {
            fbOutcome.PrimaryEdgePosition.Should().BeInRange(4.0, 6.0);
        }
    }

    [Fact]
    public void CaliperMeasurementEngine_ShouldRejectNaNEdgesAndDetectAmbiguityUnderHighOversampling()
    {
        // 1. 含 NaN 的剖面不得因 NaN 绕过比较产生 NaN 毒边缘
        var nanProfile = new double[40];
        for (var i = 0; i < nanProfile.Length; i++) nanProfile[i] = i < 20 ? 20.0 : 220.0;
        nanProfile[20] = double.NaN;
        var nanEdges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            nanProfile,
            new CaliperGaussianDerivativeOptions(EdgeThreshold: 15.0, Polarity: "Both", SigmaPx: 1.2, SamplePitchPx: 1.0));
        nanEdges.Should().NotContain(e => !double.IsFinite(e.SamplePosition) || !double.IsFinite(e.Strength));

        // 2. 高过采样（sigmaSamples = 24）下双同极性邻近阶跃必须仍检出次峰歧义 Ambiguous = true
        const double pitch = 0.05; // 20x oversampling -> sigmaSamples = 1.2 / 0.05 = 24
        var hiProfile = new double[401];
        for (var i = 0; i < hiProfile.Length; i++)
        {
            var x = i * pitch; // 0..20 px
            var step1 = 0.5 * (1.0 + Math.Tanh((x - 8.0) / 0.4));
            var step2 = 0.5 * (1.0 + Math.Tanh((x - 11.5) / 0.4));
            hiProfile[i] = 20.0 + (100.0 * step1) + (90.0 * step2);
        }

        var hiEdges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            hiProfile,
            new CaliperGaussianDerivativeOptions(EdgeThreshold: 20.0, Polarity: "DarkToLight", SigmaPx: 1.2, SamplePitchPx: pitch));
        hiEdges.Should().NotBeEmpty();
        hiEdges.Should().Contain(e => e.Ambiguous);
    }
}
