using System.Globalization;
using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Memory;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Matching, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class GradientShapeMatchCoreTests
{
    [Fact]
    public void TryResolveSearchRoi_ShouldClipPartialOverflowAndRejectEmptyOrOutOfBoundsRoi()
    {
        GradientShapeMatchCore.TryResolveSearchRoi(false, -50, -50, 0, 0, 320, 240, out var fullRoi, out _)
            .Should().BeTrue();
        fullRoi.Should().Be(new GradientSearchRoi(0, 0, 320, 240));

        // 右下边界部分越界裁剪
        GradientShapeMatchCore.TryResolveSearchRoi(true, 260, 190, 120, 100, 320, 240, out var rightBottomRoi, out _)
            .Should().BeTrue();
        rightBottomRoi.Should().Be(new GradientSearchRoi(260, 190, 60, 50));

        // 左上负坐标部分越界裁剪（不得先把负起点钳到 0 再保留原宽高）
        GradientShapeMatchCore.TryResolveSearchRoi(true, -25, -15, 100, 80, 320, 240, out var leftTopRoi, out _)
            .Should().BeTrue();
        leftTopRoi.Should().Be(new GradientSearchRoi(0, 0, 75, 65));

        // RoiWidth <= 0 / RoiHeight <= 0 拒绝
        GradientShapeMatchCore.TryResolveSearchRoi(true, 10, 10, 0, 50, 320, 240, out _, out var zeroWidthErr)
            .Should().BeFalse();
        zeroWidthErr.Should().Contain("大于 0");

        // 完全越出场景边界（右侧、下侧、左侧负向）拒绝
        GradientShapeMatchCore.TryResolveSearchRoi(true, 320, 10, 50, 50, 320, 240, out _, out var outRightErr)
            .Should().BeFalse();
        outRightErr.Should().Contain("超出");

        GradientShapeMatchCore.TryResolveSearchRoi(true, -80, 10, 60, 50, 320, 240, out _, out var outLeftErr)
            .Should().BeFalse();
        outLeftErr.Should().Contain("超出");
    }

    [Fact]
    public void RestoreSceneMatch_ShouldAddRoiOffsetAndComputeRotatedCornersInSceneCoordinates()
    {
        var roi = new GradientSearchRoi(120, 80, 160, 140);

        // 奇数模板 41x21，0 度匹配在 ROI 内 (50, 40) -> 原图中心 (170, 120)
        var restored0 = GradientShapeMatchCore.RestoreSceneMatch(
            new GradientShapeCandidate(50, 40, 0.0, 95.0),
            roi,
            templateWidth: 41,
            templateHeight: 21);

        restored0.SceneX.Should().Be(170);
        restored0.SceneY.Should().Be(120);
        restored0.BoundingWidth.Should().Be(41);
        restored0.BoundingHeight.Should().Be(21);
        restored0.Corners.Should().HaveCount(4);
        restored0.Corners[0].X.Should().BeApproximately(149.5, 1e-6);
        restored0.Corners[0].Y.Should().BeApproximately(109.5, 1e-6);
        restored0.Corners[2].X.Should().BeApproximately(190.5, 1e-6);
        restored0.Corners[2].Y.Should().BeApproximately(130.5, 1e-6);

        // 90 度旋转后宽高包络互换：21x41
        var restored90 = GradientShapeMatchCore.RestoreSceneMatch(
            new GradientShapeCandidate(50, 40, 90.0, 92.5),
            roi,
            templateWidth: 41,
            templateHeight: 21);

        restored90.SceneX.Should().Be(170);
        restored90.SceneY.Should().Be(120);
        restored90.BoundingWidth.Should().Be(21);
        restored90.BoundingHeight.Should().Be(41);
    }

    [Fact]
    public void BuildAngleGrid_ShouldHandleZeroRangeAndAlwaysIncludeZeroBaselineForNonDivisibleStep()
    {
        var single = GradientShapeMatchCore.BuildAngleGrid(0, 5);
        single.Should().Equal(0.0);

        // 非整除步长：15 % 10 != 0，必须包含 0° 基准及对称边界 ±15°
        var nonDivisible = GradientShapeMatchCore.BuildAngleGrid(15, 10);
        nonDivisible.Should().Equal(-15.0, -10.0, 0.0, 10.0, 15.0);

        var fullCircleOddStep = GradientShapeMatchCore.BuildAngleGrid(180, 7);
        fullCircleOddStep.Should().Contain(0.0);
        fullCircleOddStep.First().Should().Be(-180.0);
        fullCircleOddStep.Last().Should().Be(180.0);
        for (var i = 0; i < fullCircleOddStep.Length; i++)
        {
            fullCircleOddStep[i].Should().Be(-fullCircleOddStep[^(i + 1)]);
        }
    }

    [Fact]
    public void SuppressNonMax_OnNarrowElongatedTemplate_ShouldSuppressLongAxisDuplicatesButKeepParallelNeighbor()
    {
        // 窄长模板 120x16，沿长轴偏移 25px 的同一目标重复响应应被抑制，而短轴侧向相距 22px 的平行独立目标应保留
        var candidates = new[]
        {
            new GradientShapeCandidate(100, 50, 0.0, 96.0),
            new GradientShapeCandidate(125, 51, 0.0, 93.0), // 同一窄长目标沿长轴偏移 25px (> 旧版 5px 半径)
            new GradientShapeCandidate(78, 49, 2.0, 91.0),  // 同一窄长目标另一侧重复峰
            new GradientShapeCandidate(100, 72, 0.0, 89.0)  // 短轴方向相距 22px 的第二个平行窄长目标
        };

        var kept = GradientShapeMatchCore.SuppressNonMax(candidates, templateWidth: 120, templateHeight: 16, topK: 5);

        kept.Should().HaveCount(2);
        kept[0].LocalX.Should().Be(100);
        kept[0].LocalY.Should().Be(50);
        kept[1].LocalX.Should().Be(100);
        kept[1].LocalY.Should().Be(72);
    }

    [Fact]
    public void TrainModelAndSearchScene_PureManagedOddAndEvenTemplates_ShouldAvoidHalfPixelCollapseAndSupportCancellation()
    {
        // 构造 21x21（奇数）与 20x20（偶数）合成非对称 L 形梯度场
        var (oddGx, oddGy) = BuildSyntheticLShapeGradients(21, 21, offsetX: 4, offsetY: 4);
        var oddModel = GradientShapeMatchCore.TrainModel(oddGx, oddGy, 21, 21, magnitudeThreshold: 30, angleRange: 180, angleStep: 90);
        var oddZero = oddModel.RotatedModels.Single(m => m.Angle == 0.0);
        var odd180 = oddModel.RotatedModels.Single(m => m.Angle == 180.0);

        // 奇数中心 (21-1)*0.5 = 10.0，0° 与 180° 旋转特征点不得发生半像素舍入折叠
        oddZero.OffsetX.Zip(oddZero.OffsetY).Distinct().Count().Should().Be(oddZero.Directions.Length);
        odd180.OffsetX.Zip(odd180.OffsetY).Distinct().Count().Should().Be(odd180.Directions.Length);

        // 偶数 20x20 模板旋转 180° 后放入 64x64 场景，验证无 1px 中心漂移且支持低于 66.7% 的 MinScore
        var (evenGx, evenGy) = BuildSyntheticLShapeGradients(20, 20, offsetX: 4, offsetY: 4);
        var evenModel = GradientShapeMatchCore.TrainModel(evenGx, evenGy, 20, 20, magnitudeThreshold: 30, angleRange: 180, angleStep: 15);

        GradientShapeMatchCore.TryValidateSearchRegionForModel(new GradientSearchRoi(0, 0, 10, 10), evenModel, out var smallRoiErr)
            .Should().BeFalse();
        smallRoiErr.Should().Contain("小于");

        var (sceneGx, sceneGy) = PlaceTemplateGradientsInScene(evenGx, evenGy, 20, 20, 64, 64, topLeftX: 22, topLeftY: 18, rotate180: true);
        var matches = GradientShapeMatchCore.SearchScene(sceneGx, sceneGy, 64, 64, evenModel, magnitudeThreshold: 30, minScore: 45.0, topK: 1);

        matches.Should().ContainSingle();
        matches[0].LocalX.Should().Be(32); // topLeftX(22) + anchorX(20/2=10) = 32
        matches[0].LocalY.Should().Be(28); // topLeftY(18) + anchorY(20/2=10) = 28
        Math.Abs(matches[0].Angle).Should().Be(180.0);

        // 低特征空白梯度场必须抛出 [InvalidTemplate]
        Action lowFeatureAct = () => GradientShapeMatchCore.TrainModel(new short[16 * 16], new short[16 * 16], 16, 16, 30, 30, 5);
        lowFeatureAct.Should().Throw<GradientShapeInvalidTemplateException>()
            .Which.Message.Should().Contain("[InvalidTemplate]");

        // 取消令牌必须及时抛出 OperationCanceledException
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Action cancelTrain = () => GradientShapeMatchCore.TrainModel(oddGx, oddGy, 21, 21, 30, 180, 1, cts.Token);
        cancelTrain.Should().Throw<OperationCanceledException>();

        Action cancelSearch = () => GradientShapeMatchCore.SearchScene(sceneGx, sceneGy, 64, 64, evenModel, 30, 50.0, 1, cts.Token);
        cancelSearch.Should().Throw<OperationCanceledException>();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("-1")]
    [InlineData("105")]
    [InlineData("invalid")]
    public void ValidateParameters_ShouldRejectNonFiniteAndOutOfRangeMinScore(string rawMinScore)
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        var op = new Operator("grad_invalid_score", OperatorType.GradientShapeMatch, 0, 0);
        op.AddParameter(CreateParam("MinScore", rawMinScore, "double"));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
        GradientShapeMatchCore.TryParseStrictDouble(double.NaN, out _).Should().BeFalse();
        GradientShapeMatchCore.TryParseStrictDouble(double.PositiveInfinity, out _).Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_ShouldIgnoreRoiWhenDisabledAndEnforceCultureInvariantParsing()
    {
        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);

        // 默认回退值必须与 [OperatorParam] DefaultValue 完全一致
        var defaultOp = new Operator("grad_defaults", OperatorType.GradientShapeMatch, 0, 0);
        GradientShapeMatchCore.TryParseParameters(defaultOp, out var defaults, out _).Should().BeTrue();
        defaults.TemplatePath.Should().BeEmpty();
        defaults.MinScore.Should().Be(80.0);
        defaults.TopK.Should().Be(1);
        defaults.AngleRange.Should().Be(180);
        defaults.AngleStep.Should().Be(1);
        defaults.MagnitudeThreshold.Should().Be(30);
        defaults.EnableCache.Should().BeTrue();
        defaults.UseRoi.Should().BeFalse();

        // UseRoi=false 时忽略无效 ROI 参数
        var disabledRoiOp = new Operator("grad_roi_ignored", OperatorType.GradientShapeMatch, 0, 0);
        disabledRoiOp.AddParameter(CreateParam("UseRoi", false, "bool"));
        disabledRoiOp.AddParameter(CreateParam("RoiWidth", 0, "int"));
        disabledRoiOp.AddParameter(CreateParam("RoiHeight", -20, "int"));
        disabledRoiOp.AddParameter(CreateParam("RoiX", "NaN", "int"));
        sut.ValidateParameters(disabledRoiOp).IsValid.Should().BeTrue();

        // UseRoi=true 时严格拦截 RoiWidth<=0 或非有限值
        var enabledInvalidRoiOp = new Operator("grad_roi_active_invalid", OperatorType.GradientShapeMatch, 0, 0);
        enabledInvalidRoiOp.AddParameter(CreateParam("UseRoi", true, "bool"));
        enabledInvalidRoiOp.AddParameter(CreateParam("RoiWidth", 0, "int"));
        enabledInvalidRoiOp.AddParameter(CreateParam("RoiHeight", 60, "int"));
        sut.ValidateParameters(enabledInvalidRoiOp).IsValid.Should().BeFalse();

        // 逗号小数区域设置（de-DE）下仍须按 InvariantCulture 正确解析 "82.5"
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var invariantOp = new Operator("grad_culture", OperatorType.GradientShapeMatch, 0, 0);
            invariantOp.AddParameter(CreateParam("MinScore", "82.5", "double"));
            GradientShapeMatchCore.TryParseParameters(invariantOp, out var parsed, out _).Should().BeTrue();
            parsed.MinScore.Should().BeApproximately(82.5, 1e-9);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void TryValidateSearchRegionForModel_NonSquareRotatedTemplate_ShouldUsePermittedRotatedBoundsAndMatchIn86x86Region()
    {
        // 100x20 窄长非方形模板：未旋转包络约 94x14（无法放入 86x86），但旋转 45° 后包络约 76x76（可放入 86x86）
        var (tplGx, tplGy) = BuildSyntheticLShapeGradients(100, 20, offsetX: 3, offsetY: 3);
        var model45 = GradientShapeMatchCore.TrainModel(tplGx, tplGy, 100, 20, magnitudeThreshold: 30, angleRange: 45, angleStep: 5);

        GradientShapeMatchCore.TryValidateSearchRegionForModel(new GradientSearchRoi(0, 0, 86, 86), model45, out var fitErr)
            .Should().BeTrue(fitErr);

        // 将 45° 旋转模型的方向特征放置到 86x86 场景中心 (43, 43)，验证纯托管检索可正常命中
        var rot45 = model45.RotatedModels.Single(m => m.Angle == 45.0);
        var sceneGx = new short[86 * 86];
        var sceneGy = new short[86 * 86];
        // 先填充 1px 邻域模拟 3x3 Sobel 边缘响应宽度（供步长 2 粗搜命中），再写入精确中心特征点使 (43, 43) 取得唯一满分峰值
        for (var i = 0; i < rot45.Directions.Length; i++)
        {
            int sx = 43 + rot45.OffsetX[i];
            int sy = 43 + rot45.OffsetY[i];
            double theta = rot45.Directions[i] * (Math.PI / 4.0);
            short gx = (short)Math.Round(90.0 * Math.Cos(theta));
            short gy = (short)Math.Round(90.0 * Math.Sin(theta));
            foreach (var (nx, ny) in new[] { (sx + 1, sy), (sx, sy + 1), (sx + 1, sy + 1) })
            {
                if ((uint)nx < 86u && (uint)ny < 86u)
                {
                    sceneGx[(ny * 86) + nx] = gx;
                    sceneGy[(ny * 86) + nx] = gy;
                }
            }
        }

        for (var i = 0; i < rot45.Directions.Length; i++)
        {
            int sx = 43 + rot45.OffsetX[i];
            int sy = 43 + rot45.OffsetY[i];
            double theta = rot45.Directions[i] * (Math.PI / 4.0);
            sceneGx[(sy * 86) + sx] = (short)Math.Round(180.0 * Math.Cos(theta));
            sceneGy[(sy * 86) + sx] = (short)Math.Round(180.0 * Math.Sin(theta));
        }

        var matches = GradientShapeMatchCore.SearchScene(sceneGx, sceneGy, 86, 86, model45, magnitudeThreshold: 30, minScore: 80.0, topK: 1);
        matches.Should().ContainSingle();
        matches[0].LocalX.Should().Be(43);
        matches[0].LocalY.Should().Be(43);
        matches[0].Angle.Should().Be(45.0);

        // AngleRange=0 仅允许 0° 模型（宽度 > 86），在 86x86 区域内必须拒绝
        var model0 = GradientShapeMatchCore.TrainModel(tplGx, tplGy, 100, 20, magnitudeThreshold: 30, angleRange: 0, angleStep: 5);
        GradientShapeMatchCore.TryValidateSearchRegionForModel(new GradientSearchRoi(0, 0, 86, 86), model0, out var zeroRangeErr)
            .Should().BeFalse();
        zeroRangeErr.Should().Contain("小于");

        // 即使 AngleRange=45，当搜索区域缩小到 60x60（小于任意许可旋转角度包络）时仍必须拒绝
        GradientShapeMatchCore.TryValidateSearchRegionForModel(new GradientSearchRoi(0, 0, 60, 60), model45, out var undersizedErr)
            .Should().BeFalse();
        undersizedErr.Should().Contain("小于");
    }

    [Fact]
    public void GradientShapeMatchOperator_Metadata_ShouldDeclareVersionDependenciesAndParameterRules()
    {
        var type = typeof(GradientShapeMatchOperator);
        var meta = type.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.3.0");

        var contractProviderAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractProviderAttr.Should().NotBeNull();
        contractProviderAttr!.ProviderType.Should().Be(typeof(GradientShapeMatchImageContractProvider));

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(static a => a.DependencyType)
            .ToArray();
        deps.Should().Contain(typeof(GradientShapeMatchCore));
        deps.Should().Contain(typeof(GradientShapeMatcher));
        deps.Should().Contain(typeof(GradientShapeMatchImageContractProvider));
        deps.Should().Contain(typeof(ImageContractVariantFactory));
        deps.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
        deps.Should().Contain(typeof(OperatorImageDepthHelper));
        deps.Should().Contain(typeof(ResourceFingerprint));

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToDictionary(static r => r.Parameter, StringComparer.OrdinalIgnoreCase);

        rules.Should().ContainKey("TemplatePath");
        rules["TemplatePath"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Optional);
        rules["TemplatePath"].ResourceKind.Should().Be(OperatorResourceKind.TemplateResource);
        rules["TemplatePath"].SatisfiedByInputPorts.Should().Contain("Template");
        rules["TemplatePath"].ReasonCode.Should().Be("GRADIENT_SHAPE_MATCH_TEMPLATE_FROM_PORT_OR_FILE");

        foreach (var roiParam in new[] { "RoiX", "RoiY", "RoiWidth", "RoiHeight" })
        {
            rules.Should().ContainKey(roiParam);
            rules[roiParam].DisabledWhenAll.Should().Contain("UseRoi==false");
            rules[roiParam].HiddenWhenAll.Should().Contain("UseRoi==false");
            rules[roiParam].IgnoredWhenAll.Should().Contain("UseRoi==false");
            rules[roiParam].ReasonCode.Should().Be("TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED");
        }

        var scanned = new OperatorMetadataScanner().Scan().Single(m => m.Type == OperatorType.GradientShapeMatch);
        var templateParam = scanned.Parameters.Single(p => p.Name == "TemplatePath");
        templateParam.IsRequired.Should().BeFalse();

        var disabledStates = OperatorParameterConstraintEvaluator.ResolveStates(
                scanned,
                new Dictionary<string, object?> { ["UseRoi"] = false })
            .ToDictionary(static s => s.Constraint.Parameter, StringComparer.OrdinalIgnoreCase);
        disabledStates["RoiWidth"].EffectiveDisabled.Should().BeTrue();
        disabledStates["RoiWidth"].EffectiveVisible.Should().BeFalse();
        disabledStates["RoiWidth"].EffectiveIgnored.Should().BeTrue();
    }

    [Fact]
    public void ImageContractProvider_ShouldDeclare56ExactVariantsWithZeroUnknownAndNoMinMaxPolicy()
    {
        var provider = new GradientShapeMatchImageContractProvider();
        var contracts = provider.GetContracts(OperatorType.GradientShapeMatch, ["Image", "Template"], OperatorLifecycle.Stable);

        contracts.Should().HaveCount(2);
        contracts.Select(c => c.InputPort).Should().BeEquivalentTo(["Image", "Template"]);

        var allVariants = contracts.SelectMany(c => c.Variants).ToList();
        allVariants.Should().HaveCount(56);
        allVariants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

        foreach (var contract in contracts)
        {
            contract.Variants.Should().HaveCount(28);
            contract.ImplicitConversionPolicy.Should().NotContain("MinMax", "must describe affine range / linear quantization without MinMax substring");
            contract.SupportedDepths.Should().BeEquivalentTo(["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"]);
            contract.SupportedChannels.Should().BeEquivalentTo([1, 3, 4]);

            var cv8uC1 = contract.Variants.Single(v => v.Depth == "CV_8U" && v.Channels == 1);
            cv8uC1.Admission.Should().Be(ImageContractAdmission.Allowed);
            cv8uC1.Verification.Should().Be(ImageContractVerification.VerifiedSupport);

            foreach (var floatDepth in new[] { "CV_32F", "CV_64F" })
            {
                foreach (var ch in new[] { 1, 3, 4 })
                {
                    var v = contract.Variants.Single(x => x.Depth == floatDepth && x.Channels == ch);
                    v.Admission.Should().Be(ImageContractAdmission.Allowed);
                    v.Verification.Should().Be(ImageContractVerification.VerifiedConversion);
                    v.InputValuePolicy.Should().Be(ImageContractInputValuePolicy.RejectNonFinite);
                    v.FailureCode.Should().Be("IMAGE_NONFINITE_INPUT");
                }
            }

            foreach (var v in contract.Variants.Where(x => x.Channels == 2 && x.Depth is "CV_8U" or "CV_16U" or "CV_16S" or "CV_32F" or "CV_64F"))
            {
                v.Admission.Should().Be(ImageContractAdmission.Rejected);
                v.FailureCode.Should().Be("IMAGE_CHANNELS_UNSUPPORTED");
            }

            foreach (var v in contract.Variants.Where(x => x.Depth is "CV_8S" or "CV_32S"))
            {
                v.Admission.Should().Be(ImageContractAdmission.Rejected);
                v.FailureCode.Should().Be("IMAGE_DEPTH_UNSUPPORTED");
            }

            foreach (var v in contract.Variants)
            {
                v.ConversionPolicy.Should().NotContain("MinMax");
            }
        }
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlacePreserveExtensionKeysAndRejectCollisions()
    {
        var imageSentinel = new object();
        var templateSentinel = new object();
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["image"] = imageSentinel,
            ["TEMPLATE"] = templateSentinel,
            ["MinScore"] = 72.5,
            ["AngleStep"] = 3,
            ["__spatial_context__"] = "sidecar"
        };

        GradientShapeMatchCore.TryNormalizeInputPorts(inputs, out var error).Should().BeTrue(error);
        inputs.Should().ContainKey("Image").WhoseValue.Should().BeSameAs(imageSentinel);
        inputs.Should().ContainKey("Template").WhoseValue.Should().BeSameAs(templateSentinel);
        inputs.Should().NotContainKey("image");
        inputs.Should().NotContainKey("TEMPLATE");
        inputs["MinScore"].Should().Be(72.5);
        inputs["AngleStep"].Should().Be(3);
        inputs["__spatial_context__"].Should().Be("sidecar");

        var collision = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Image"] = imageSentinel,
            ["image"] = templateSentinel
        };
        GradientShapeMatchCore.TryNormalizeInputPorts(collision, out var collisionErr).Should().BeFalse();
        collisionErr.Should().Contain("冲突");
    }

    [Fact]
    public void StrictParsingAndWideCanvasHelpers_ShouldRejectBoolThousandsAndSupport32768Canvas()
    {
        GradientShapeMatchCore.TryParseStrictDouble(true, out _).Should().BeFalse();
        GradientShapeMatchCore.TryParseStrictDouble(false, out _).Should().BeFalse();
        GradientShapeMatchCore.TryParseStrictDouble("1,000", out _).Should().BeFalse();
        GradientShapeMatchCore.TryParseStrictDouble("NaN", out _).Should().BeFalse();
        GradientShapeMatchCore.TryParseStrictDouble("Infinity", out _).Should().BeFalse();

        GradientShapeMatchCore.TryParseStrictInt(true, out _).Should().BeFalse();
        GradientShapeMatchCore.TryParseStrictInt("1,000", out _).Should().BeFalse();
        GradientShapeMatchCore.TryParseStrictInt("12.5", out _).Should().BeFalse();

        using var sut = new GradientShapeMatchOperator(NullLogger<GradientShapeMatchOperator>.Instance);
        var emptyTemplateOp = new Operator("grad_empty_tpl", OperatorType.GradientShapeMatch, 0, 0);
        emptyTemplateOp.AddParameter(CreateParam("TemplatePath", "", "file"));
        sut.ValidateParameters(emptyTemplateOp).IsValid.Should().BeTrue();

        GradientShapeMatchCore.TryResolveSearchRoi(true, 19000, 8, 200, 48, 20000, 64, out var wideRoi, out var wideErr)
            .Should().BeTrue(wideErr);
        wideRoi.Should().Be(new GradientSearchRoi(19000, 8, 200, 48));

        GradientShapeMatchCore.TryResolveSearchRoi(false, 0, 0, 0, 0, 32768, 64, out var maxRoi, out var maxErr)
            .Should().BeTrue(maxErr);
        maxRoi.Width.Should().Be(32768);

        GradientShapeMatchCore.TryResolveSearchRoi(false, 0, 0, 0, 0, 32769, 64, out _, out var overErr)
            .Should().BeFalse();
        overErr.Should().Contain("32768");

        var segments = GradientShapeMatchCore.BisectLineSegment(0, 10, 20000, 10);
        segments.Count.Should().BeGreaterThan(2);
        segments.All(s => Math.Abs((long)s.X2 - s.X1) <= GradientShapeMatchCore.LargeCanvasBisectSpan).Should().BeTrue();
    }

    private static Parameter CreateParam(string name, object value, string dataType) =>
        new(Guid.NewGuid(), name, name, string.Empty, dataType, value);

    private static (short[] gx, short[] gy) BuildSyntheticLShapeGradients(int width, int height, int offsetX, int offsetY)
    {
        var gx = new short[width * height];
        var gy = new short[width * height];
        for (var y = offsetY; y < height - offsetY; y++)
        {
            gx[(y * width) + offsetX] = 180;
            gx[(y * width) + offsetX + 2] = -180;
        }

        for (var x = offsetX; x < width - offsetX; x++)
        {
            gy[((height - offsetY - 1) * width) + x] = -180;
            gy[((height - offsetY - 3) * width) + x] = 180;
        }

        return (gx, gy);
    }

    private static (short[] gx, short[] gy) PlaceTemplateGradientsInScene(
        short[] tplGx, short[] tplGy, int tplW, int tplH, int sceneW, int sceneH, int topLeftX, int topLeftY, bool rotate180)
    {
        var gx = new short[sceneW * sceneH];
        var gy = new short[sceneW * sceneH];
        for (var y = 0; y < tplH; y++)
        {
            for (var x = 0; x < tplW; x++)
            {
                int srcIdx = (y * tplW) + x;
                int dstX = topLeftX + (rotate180 ? (tplW - 1 - x) : x);
                int dstY = topLeftY + (rotate180 ? (tplH - 1 - y) : y);
                int dstIdx = (dstY * sceneW) + dstX;
                gx[dstIdx] = (short)(rotate180 ? -tplGx[srcIdx] : tplGx[srcIdx]);
                gy[dstIdx] = (short)(rotate180 ? -tplGy[srcIdx] : tplGy[srcIdx]);
            }
        }

        return (gx, gy);
    }

    [Fact]
    public void TrainModel_WithZeroMagnitudeThresholdOnFlatImage_ShouldNotAcceptZeroGradientNoiseAsFeatures()
    {
        var flatGx = new short[32 * 32];
        var flatGy = new short[32 * 32];

        Action act = () => GradientShapeMatchCore.TrainModel(flatGx, flatGy, 32, 32, magnitudeThreshold: 0, angleRange: 0, angleStep: 5);
        act.Should().Throw<GradientShapeInvalidTemplateException>();
    }
}
