using System.Collections;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using DetectionResult = ClearVision.Product.Core.ValueObjects.DetectionResult;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(
    TestDomain.Data,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "operator-quality")]
public sealed class BoxNmsCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110DependenciesSingleCnfRulesAndImageContractProvider()
    {
        var operatorType = typeof(BoxNmsOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
        meta.DisplayName.Should().Be("候选框抑制");
        meta.CategoryId.Should().Be(OperatorCategoryId.DataProcessing);

        var contractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(BoxNmsImageContractProvider));

        var dependencyTypes = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Where(attr => attr.DependencyType != null)
            .Select(attr => attr.DependencyType!)
            .ToArray();
        dependencyTypes.Should().Contain(
        [
            typeof(BoxNmsCore),
            typeof(BoxNmsImageContractProvider),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(2);
        rules.Select(r => r.Parameter.ToLowerInvariant()).Should().OnlyHaveUniqueItems();

        var metadata = new OperatorFactory().GetMetadata(OperatorType.BoxNms)!;
        metadata.InputPorts.Select(p => p.Name).Should().Equal("Detections", "Image", "SourceImage");
        metadata.OutputPorts.Select(p => p.Name).Should().Contain(
            ["Detections", "Image", "Count", "InputCount", "SuppressedCount", "SuppressedDetections", "Diagnostics"]);
        metadata.Parameters.Single(p => p.Name == "ShowSuppressed").DisplayName.Should().Be("显示被抑制框");
        metadata.Parameters.Single(p => p.Name == "ClassAgnostic").DefaultValue.Should().Be(false);
    }

    [Fact]
    public void ImageContractProvider_ShouldGenerate28ExactVariantsForBothImageAndSourceImageWithZeroUnknownAndNoMinMax()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.BoxNms)!;
        metadata.ImageInputContracts.Select(c => c.InputPort)
            .OrderBy(n => n, StringComparer.Ordinal)
            .Should().Equal("Image", "SourceImage");

        foreach (var contract in metadata.ImageInputContracts)
        {
            contract.SupportedDepths.Should().Equal("CV_8U", "CV_16U", "CV_32F");
            contract.SupportedChannels.Should().Equal(1, 3, 4);
            contract.NonFinitePolicy.Should().Be("RejectNaNAndInfinityForFloatingVariants");
            contract.ImplicitConversionPolicy.Should().NotContainEquivalentOf("MinMax");
            contract.Variants.Should().HaveCount(28);
            contract.Variants.Should().NotContain(v =>
                v.Admission == ImageContractAdmission.Unknown ||
                v.Verification == ImageContractVerification.Unknown);

            var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToArray();
            allowed.Should().HaveCount(9);
            allowed.Single(v => v.Depth == "CV_8U" && v.Channels == 3)
                .Verification.Should().Be(ImageContractVerification.VerifiedSupport);
            allowed.Where(v => !(v.Depth == "CV_8U" && v.Channels == 3))
                .Should().OnlyContain(v =>
                    v.Verification == ImageContractVerification.VerifiedConversion &&
                    !string.IsNullOrWhiteSpace(v.ConversionPolicy) &&
                    !string.IsNullOrWhiteSpace(v.OutputDepthPolicy) &&
                    !string.IsNullOrWhiteSpace(v.DynamicRangePolicy) &&
                    !string.IsNullOrWhiteSpace(v.FailureCode));
            allowed.Where(v => v.Depth == "CV_32F")
                .Should().OnlyContain(v =>
                    v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                    v.FailureCode == BoxNmsCore.FailureCodeNonFiniteInput);

            contract.Variants.Where(v => v.Channels == 2 && v.Depth is "CV_8U" or "CV_16U" or "CV_32F")
                .Should().HaveCount(3)
                .And.OnlyContain(v =>
                    v.Admission == ImageContractAdmission.Rejected &&
                    v.Verification == ImageContractVerification.VerifiedRejection &&
                    v.FailureCode == BoxNmsCore.FailureCodeChannelsUnsupported);

            contract.Variants.Where(v => v.Depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F")
                .Should().HaveCount(16)
                .And.OnlyContain(v =>
                    v.Admission == ImageContractAdmission.Rejected &&
                    v.Verification == ImageContractVerification.VerifiedRejection &&
                    v.FailureCode == BoxNmsCore.FailureCodeDepthUnsupported);
        }

        var fallbackContracts = new BoxNmsImageContractProvider().GetContracts(
            OperatorType.BoxNms,
            Array.Empty<string>(),
            OperatorLifecycle.Stable);
        fallbackContracts.Select(c => c.InputPort).Should().Equal("Image", "SourceImage");
    }

    [Fact]
    public void TryParseParameters_WithDefaultsAndValidInvariantInputs_ShouldSucceed()
    {
        var defaultOp = new Operator("BoxNms", OperatorType.BoxNms, 0, 0);
        BoxNmsCore.TryParseParameters(defaultOp, out var defaults, out var defaultError).Should().BeTrue(defaultError);
        defaults.IouThreshold.Should().Be(0.45);
        defaults.ScoreThreshold.Should().Be(0.25);
        defaults.MaxDetections.Should().Be(100);
        defaults.ShowSuppressed.Should().BeTrue();
        defaults.ClassAgnostic.Should().BeFalse();

        var customOp = CreateOperator(new Dictionary<string, object?>
        {
            ["IouThreshold"] = "0.6",
            ["ScoreThreshold"] = "0.0",
            ["MaxDetections"] = "25",
            ["ShowSuppressed"] = "false",
            ["ClassAgnostic"] = "true"
        });
        BoxNmsCore.TryParseParameters(customOp, out var custom, out var customError).Should().BeTrue(customError);
        custom.IouThreshold.Should().Be(0.6);
        custom.ScoreThreshold.Should().Be(0.0);
        custom.MaxDetections.Should().Be(25);
        custom.ShowSuppressed.Should().BeFalse();
        custom.ClassAgnostic.Should().BeTrue();
        BoxNmsCore.ValidateParameters(customOp).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("IouThreshold", 0.05)]
    [InlineData("IouThreshold", 1.01)]
    [InlineData("IouThreshold", "NaN")]
    [InlineData("IouThreshold", "Infinity")]
    [InlineData("IouThreshold", "-Infinity")]
    [InlineData("IouThreshold", "0,5")]
    [InlineData("IouThreshold", true)]
    [InlineData("ScoreThreshold", -0.001)]
    [InlineData("ScoreThreshold", 1.001)]
    [InlineData("ScoreThreshold", "NaN")]
    [InlineData("ScoreThreshold", false)]
    [InlineData("MaxDetections", 0)]
    [InlineData("MaxDetections", 1001)]
    [InlineData("MaxDetections", 2.5)]
    [InlineData("MaxDetections", "1,000")]
    [InlineData("MaxDetections", true)]
    [InlineData("ShowSuppressed", "yes")]
    [InlineData("ShowSuppressed", 1)]
    [InlineData("ClassAgnostic", "no")]
    [InlineData("ClassAgnostic", 0)]
    public void ValidateParameters_WithMalformedOrOutOfRangeValues_ShouldFailClosed(string paramName, object invalidValue)
    {
        var op = CreateOperator(new Dictionary<string, object?> { [paramName] = invalidValue });

        BoxNmsCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
        BoxNmsCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ComputeIoU_AtLargeCoordinatesAndHugeAreas_ShouldMaintainDoublePrecisionWithoutOverflowOrCancellation()
    {
        // 在 X = 1e16 处，float 与朴素 (x + w) 双精度加法均会发生灾难性精度丢失；
        // 局部偏移一维交集公式在 [1e16, 1e16 + 3] 与 [1e16 + 2, 1e16 + 5] 上精确得到 inter = 1*10 = 10, union = 50 -> IoU = 0.2
        const double anchor = 1e16;
        var largeCoordIou = BoxNmsCore.ComputeIoU(
            anchor, 0.0, 3.0, 10.0,
            anchor + 2.0, 0.0, 3.0, 10.0);
        largeCoordIou.Should().BeApproximately(0.2, 1e-12);

        // 在 X = 1e12 处完全不重叠的两个框（旧 float 转换会将 1e12 与 1e12+20 坍缩为同一 float 误判 IoU=1）
        var disjointLargeCoordIou = BoxNmsCore.ComputeIoU(
            1e12, 50.0, 10.0, 10.0,
            1e12 + 20.0, 50.0, 10.0, 10.0);
        disjointLargeCoordIou.Should().Be(0.0);

        // 单精度面积溢出区间：Width = Height = 2e19 -> Area = 4e38 > float.MaxValue (3.4028e38)
        var hugeFloatAreaIou = BoxNmsCore.ComputeIoU(
            0.0, 0.0, 2e19, 2e19,
            1e19, 0.0, 2e19, 2e19);
        hugeFloatAreaIou.Should().BeApproximately(1.0 / 3.0, 1e-12);

        // 双精度极限面积区间：AreaA = AreaB = 1e308（朴素 areaA + areaB 会溢出为 +Infinity 导致 IoU 误算为 0）
        var nearDoubleMaxAreaIou = BoxNmsCore.ComputeIoU(
            0.0, 0.0, 1e154, 1e154,
            0.0, 0.0, 1e154, 1e154);
        nearDoubleMaxAreaIou.Should().BeApproximately(1.0, 1e-12);
    }

    [Fact]
    public void TryRunNms_ShouldHonorStrictIouThresholdInequalityAndInclusiveScoreThreshold()
    {
        // A=[0,0,30,10] (area=300), B=[10,0,30,10] (area=300) -> inter=20*10=200, union=400 -> IoU 精确等于 0.5
        // C 的 Score 精确等于 ScoreThreshold=0.25（应保留），D 的 Score=0.249999（应被预过滤）
        var boxes = new[]
        {
            new BoxNmsInputBox("chip", 0.95, 0.0, 0.0, 30.0, 10.0, 0),
            new BoxNmsInputBox("chip", 0.85, 10.0, 0.0, 30.0, 10.0, 1),
            new BoxNmsInputBox("chip", 0.25, 100.0, 0.0, 10.0, 10.0, 2),
            new BoxNmsInputBox("chip", 0.249999, 200.0, 0.0, 10.0, 10.0, 3)
        };

        var equalIouParams = new BoxNmsParameters(0.5, 0.25, 100, true, false);
        BoxNmsCore.TryRunNms(boxes, in equalIouParams, out var outcomeAtBoundary, out var err1).Should().BeTrue(err1);
        outcomeAtBoundary.BelowScoreFilteredCount.Should().Be(1);
        outcomeAtBoundary.CandidateCount.Should().Be(3);
        outcomeAtBoundary.KeptCount.Should().Be(3);
        outcomeAtBoundary.IouSuppressedCount.Should().Be(0);

        var slightlyLowerIouParams = new BoxNmsParameters(0.499999, 0.25, 100, true, false);
        BoxNmsCore.TryRunNms(boxes, in slightlyLowerIouParams, out var outcomeBelowBoundary, out var err2).Should().BeTrue(err2);
        outcomeBelowBoundary.KeptCount.Should().Be(2);
        outcomeBelowBoundary.IouSuppressedCount.Should().Be(1);
        outcomeBelowBoundary.SuppressedCandidates.Should().ContainSingle(c => c.OriginalIndex == 1);
    }

    [Fact]
    public void TryRunNms_ShouldNormalizeClassWhitespaceAndCaseOrSuppressAcrossClassesWhenClassAgnostic()
    {
        var boxes = new[]
        {
            new BoxNmsInputBox(" Defect ", 0.96, 10.0, 10.0, 40.0, 40.0, 0),
            new BoxNmsInputBox("defect\t", 0.88, 11.0, 11.0, 40.0, 40.0, 1),
            new BoxNmsInputBox("Scratch", 0.91, 10.5, 10.5, 40.0, 40.0, 2)
        };

        var classWiseParams = new BoxNmsParameters(0.5, 0.1, 100, true, ClassAgnostic: false);
        BoxNmsCore.TryRunNms(boxes, in classWiseParams, out var classWise, out var err1).Should().BeTrue(err1);
        classWise.ClassGroupCount.Should().Be(2);
        classWise.KeptCandidates.Select(c => c.OriginalIndex).Should().Equal(0, 2);
        classWise.KeptCandidates[0].Label.Should().Be(" Defect ");
        classWise.SuppressedCandidates.Select(c => c.OriginalIndex).Should().Equal(1);

        var agnosticParams = new BoxNmsParameters(0.5, 0.1, 100, true, ClassAgnostic: true);
        BoxNmsCore.TryRunNms(boxes, in agnosticParams, out var agnostic, out var err2).Should().BeTrue(err2);
        agnostic.ClassGroupCount.Should().Be(1);
        agnostic.KeptCandidates.Select(c => c.OriginalIndex).Should().Equal(0);
        agnostic.SuppressedCandidates.Select(c => c.OriginalIndex).Should().Equal(2, 1);
    }

    [Fact]
    public void TryRunNms_WhenScoresTie_ShouldBreakTiesDeterministicallyAcrossAllTieLevels()
    {
        // 所有候选框 Score 同为 0.90，互不重叠，测试多级全序：
        // Area 降序 -> X 升序 -> Y 升序 -> Label Ordinal 升序 -> Width 降序 -> OriginalIndex 升序
        var boxes = new[]
        {
            new BoxNmsInputBox("defect", 0.90, 500.0, 500.0, 10.0, 10.0, 0), // area=100, x=500, y=500, w=10, idx=0
            new BoxNmsInputBox("defect", 0.90, 500.0, 500.0, 10.0, 10.0, 1), // area=100, x=500, y=500, w=10, idx=1 (同值后置)
            new BoxNmsInputBox("defect", 0.90, 500.0, 500.0, 20.0, 5.0, 2),  // area=100, x=500, y=500, w=20 (宽更大优先)
            new BoxNmsInputBox("Defect", 0.90, 500.0, 500.0, 10.0, 10.0, 3), // area=100, x=500, y=500, Label 'D' < 'd'
            new BoxNmsInputBox("defect", 0.90, 500.0, 300.0, 10.0, 10.0, 4), // area=100, x=500, y=300 (Y 更小优先)
            new BoxNmsInputBox("defect", 0.90, 100.0, 900.0, 10.0, 10.0, 5), // area=100, x=100 (X 更小优先)
            new BoxNmsInputBox("defect", 0.90, 900.0, 900.0, 12.0, 10.0, 6)  // area=120 (Area 更大最优先)
        };

        // IouThreshold = 1.0（严格大于 1.0 才抑制），7 个候选框全部保留并完整展现八级全序破平局结果
        var keepAllParams = new BoxNmsParameters(1.0, 0.1, 100, true, ClassAgnostic: false);
        BoxNmsCore.TryRunNms(boxes, in keepAllParams, out var allKeptOutcome, out var errAll).Should().BeTrue(errAll);
        allKeptOutcome.KeptCandidates.Select(c => c.OriginalIndex)
            .Should().Equal(6, 5, 4, 3, 2, 0, 1);

        // IouThreshold = 0.5 时，同位置胜出的 #3 ("Defect") 抑制完全重合的 #0、#1（IoU=1.0>0.5），而 #2 (20x5, IoU=1/3<=0.5) 保留，被抑制列表保持 #0 -> #1 原始索引稳定次序
        var suppressParams = new BoxNmsParameters(0.5, 0.1, 100, true, ClassAgnostic: false);
        BoxNmsCore.TryRunNms(boxes, in suppressParams, out var suppressOutcome, out var errSuppress).Should().BeTrue(errSuppress);
        suppressOutcome.KeptCandidates.Select(c => c.OriginalIndex)
            .Should().Equal(6, 5, 4, 3, 2);
        suppressOutcome.SuppressedCandidates.Select(c => c.OriginalIndex)
            .Should().Equal(0, 1);
    }

    [Fact]
    public void TryRunNms_WithZeroAreaDegenerateBoxes_ShouldIsolateBeforeNmsAndConserveCounts()
    {
        var boxes = new[]
        {
            new BoxNmsInputBox("pin", 0.99, 10.0, 10.0, 0.0, 30.0, 0),   // 零宽退化框（若不隔离将因 IoU=0 误保留）
            new BoxNmsInputBox("pin", 0.98, 10.0, 10.0, 30.0, 0.0, 1),   // 零高退化框
            new BoxNmsInputBox("pin", 0.95, 10.0, 10.0, 30.0, 30.0, 2),  // 有效保留框 #1
            new BoxNmsInputBox("pin", 0.85, 11.0, 11.0, 30.0, 30.0, 3),  // 被 IoU 抑制
            new BoxNmsInputBox("pin", 0.75, 100.0, 10.0, 30.0, 30.0, 4), // 被 MaxDetections=1 截断
            new BoxNmsInputBox("pin", 0.10, 200.0, 10.0, 30.0, 30.0, 5)  // 低于 ScoreThreshold=0.25
        };

        var parameters = new BoxNmsParameters(0.5, 0.25, MaxDetections: 1, ShowSuppressed: true, ClassAgnostic: false);
        BoxNmsCore.TryRunNms(boxes, in parameters, out var outcome, out var error).Should().BeTrue(error);

        outcome.InputCount.Should().Be(6);
        outcome.DegenerateFilteredCount.Should().Be(2);
        outcome.BelowScoreFilteredCount.Should().Be(1);
        outcome.CandidateCount.Should().Be(3);
        outcome.KeptCount.Should().Be(1);
        outcome.IouSuppressedCount.Should().Be(1);
        outcome.MaxDetectionsTrimmedCount.Should().Be(1);
        outcome.SuppressedCount.Should().Be(2);
        (outcome.DegenerateFilteredCount + outcome.BelowScoreFilteredCount + outcome.CandidateCount)
            .Should().Be(outcome.InputCount);
        (outcome.KeptCount + outcome.IouSuppressedCount + outcome.MaxDetectionsTrimmedCount)
            .Should().Be(outcome.CandidateCount);
        outcome.KeptCandidates.Single().OriginalIndex.Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_PureManagedWrapperFormats_ShouldSupportDictionariesLegacyHashtablesAndJson()
    {
        var sut = new BoxNmsOperator(NullLogger<BoxNmsOperator>.Instance);
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["IouThreshold"] = 0.5,
            ["ScoreThreshold"] = 0.2,
            ["MaxDetections"] = 10
        });

        // 1. 字典包装集合（含 Left/Top/Score/ClassName 别名与双精度大坐标 1e7）
        var dictItems = new List<Dictionary<string, object>>
        {
            new() { ["ClassName"] = "Pad", ["Score"] = 0.92, ["Left"] = 1e7, ["Top"] = 20.0, ["Width"] = 10.0, ["Height"] = 10.0 },
            new() { ["Label"] = "pad", ["Confidence"] = 0.81, ["X"] = 1e7 + 20.0, ["Y"] = 20.0, ["Width"] = 10.0, ["Height"] = 10.0 }
        };
        var wrappedDictPayload = new Dictionary<string, object> { ["Detections"] = dictItems };
        var dictResult = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Detections"] = wrappedDictPayload });
        dictResult.IsSuccess.Should().BeTrue(dictResult.ErrorMessage);
        dictResult.OutputData!["Count"].Should().Be(2);

        // 2. 非泛型 ArrayList + Hashtable
        var legacyList = new ArrayList
        {
            new Hashtable { ["X"] = 10, ["Y"] = 10, ["Width"] = 40, ["Height"] = 40, ["Confidence"] = 0.95 },
            new Hashtable { ["X"] = 12, ["Y"] = 12, ["Width"] = 40, ["Height"] = 40, ["Confidence"] = 0.80 }
        };
        var legacyResult = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Detections"] = legacyList });
        legacyResult.IsSuccess.Should().BeTrue(legacyResult.ErrorMessage);
        legacyResult.OutputData!["Count"].Should().Be(1);
        legacyResult.OutputData["SuppressedCount"].Should().Be(1);

        // 3. JSON 字符串（包装对象格式）
        const string jsonPayload = """
            {
              "Detections": [
                { "Label": "wire", "Confidence": 0.91, "X": 5, "Y": 5, "Width": 30, "Height": 30 },
                { "Label": "WIRE", "Confidence": 0.72, "X": 6, "Y": 6, "Width": 30, "Height": 30 }
              ]
            }
            """;
        var jsonResult = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Detections"] = jsonPayload });
        jsonResult.IsSuccess.Should().BeTrue(jsonResult.ErrorMessage);
        jsonResult.OutputData!["Count"].Should().Be(1);
        jsonResult.OutputData["SuppressedCount"].Should().Be(1);
    }

    [Fact]
    public void TryParseDetectionList_WithCorruptedPayloads_ShouldFailClosed()
    {
        BoxNmsCore.TryParseDetectionList(null, out _, out _).Should().BeFalse();
        BoxNmsCore.TryParseDetectionList("", out _, out _).Should().BeFalse();
        BoxNmsCore.TryParseDetectionList("not-json", out _, out _).Should().BeFalse();
        BoxNmsCore.TryParseDetectionList(12345, out _, out _).Should().BeFalse();
        BoxNmsCore.TryParseDetectionList(new Dictionary<string, object> { ["Other"] = 1 }, out _, out _).Should().BeFalse();

        // null 元素
        BoxNmsCore.TryParseDetectionList(new DetectionResult[] { null! }, out _, out _).Should().BeFalse();
        BoxNmsCore.TryParseDetectionList(new object?[] { null }, out _, out _).Should().BeFalse();

        // 非有限坐标/宽高/分数
        BoxNmsCore.TryParseDetectionList(
            new[] { new DetectionResult("a", float.NaN, 0, 0, 10, 10) }, out _, out _).Should().BeFalse();
        BoxNmsCore.TryParseDetectionList(
            new[] { new DetectionResult("a", 0.9f, float.PositiveInfinity, 0, 10, 10) }, out _, out _).Should().BeFalse();
        BoxNmsCore.TryParseDetectionList(
            new[] { new DetectionResult("a", 0.9f, 0, 0, float.NegativeInfinity, 10) }, out _, out _).Should().BeFalse();

        // 负宽高
        BoxNmsCore.TryParseDetectionList(
            new[] { new DetectionResult("a", 0.9f, 10, 10, -5, 10) }, out _, out _).Should().BeFalse();
        BoxNmsCore.TryParseDetectionList(
            new[] { new DetectionResult("a", 0.9f, 10, 10, 10, -0.1f) }, out _, out _).Should().BeFalse();

        // 字典缺字段、bool 伪造与千分位陷阱
        var missingScore = new[] { new Dictionary<string, object> { ["X"] = 0, ["Y"] = 0, ["Width"] = 10, ["Height"] = 10 } };
        BoxNmsCore.TryParseDetectionList(missingScore, out _, out _).Should().BeFalse();

        var boolCoord = new[]
        {
            new Dictionary<string, object> { ["X"] = true, ["Y"] = 0, ["Width"] = 10, ["Height"] = 10, ["Confidence"] = 0.9 }
        };
        BoxNmsCore.TryParseDetectionList(boolCoord, out _, out _).Should().BeFalse();

        var thousandsCoord = new[]
        {
            new Dictionary<string, object> { ["X"] = "1,000", ["Y"] = 0, ["Width"] = 10, ["Height"] = 10, ["Confidence"] = 0.9 }
        };
        BoxNmsCore.TryParseDetectionList(thousandsCoord, out _, out _).Should().BeFalse();

        using var jsonDoc = JsonDocument.Parse("[{\"X\":10,\"Y\":10,\"Width\":20,\"Height\":20,\"Confidence\":\"NaN\"}]");
        BoxNmsCore.TryParseDetectionList(jsonDoc.RootElement, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void BuildOverlayPlan_ShouldClipHugeCoordinatesToSafeFixedPointViewportAndSkipOutOfBoundsBoxes()
    {
        var kept = new[]
        {
            // 部分在 200x150 画布内、右端延伸至 1e7（直接传 Cv2.Rectangle 会触发 XY_SHIFT=16 回绕）
            new BoxNmsCandidate("defect", "defect", 0.95, 50.0, 40.0, 1e7, 60.0, 6e8, 0),
            // 完全包住整个画布的超大框 [-1e7, -1e7] -> [1e7, 1e7]
            new BoxNmsCandidate("board", "board", 0.90, -1e7, -1e7, 2e7, 2e7, 4e14, 1),
            // 完全在视口外的超大坐标框（旧代码 (int)Math.Round(3e9) 会溢出为负数后被 Clamp 到画布左上角伪影）
            new BoxNmsCandidate("ghost_right", "ghost_right", 0.88, 3e9, 20.0, 50.0, 50.0, 2500.0, 2),
            new BoxNmsCandidate("ghost_left", "ghost_left", 0.87, -200.0, 20.0, 50.0, 50.0, 2500.0, 3)
        };
        var suppressed = new[]
        {
            new BoxNmsCandidate("defect", "defect", 0.70, 18000.0, 20.0, 100.0, 100.0, 10000.0, 4),
            new BoxNmsCandidate("defect", "defect", 0.65, 20.0, 2.0, 40.0, 40.0, 1600.0, 5)
        };
        var outcome = new BoxNmsNmsOutcome(6, 0, 0, 6, 2, 0, 3, kept, suppressed);

        // 1. 标准 200x150 画布，ShowSuppressed = true
        var plan = BoxNmsCore.BuildOverlayPlan(200, 150, in outcome, showSuppressed: true);
        plan.KeptBoxes.Should().HaveCount(2);
        plan.SuppressedBoxes.Should().HaveCount(1);
        plan.SkippedOutOfViewportCount.Should().Be(3);

        // 部分在画布内的 [50, 40] -> [1e7+50, 100] 仅绘制上、下、左 3 条裁剪线段，右边界 1e7 被安全裁掉
        var partialClipped = plan.KeptBoxes.Single(b => b.OriginalIndex == 0);
        partialClipped.Segments.Should().HaveCount(3);
        partialClipped.LabelText.Should().Be("K:defect 95%");

        foreach (var box in plan.KeptBoxes.Concat(plan.SuppressedBoxes))
        {
            box.LabelX.Should().BeInRange(0, 199);
            box.LabelY.Should().BeInRange(0, 149);
            foreach (var seg in box.Segments)
            {
                seg.X1.Should().BeInRange(0, 199);
                seg.Y1.Should().BeInRange(0, 149);
                seg.X2.Should().BeInRange(0, 199);
                seg.Y2.Should().BeInRange(0, 149);
            }
        }

        // 2. 25000x25000 超大线扫画布：所有绘制端点严格受限于 SafeFixedPointDrawLimit (16384)
        var giantCanvasPlan = BoxNmsCore.BuildOverlayPlan(25_000, 25_000, in outcome, showSuppressed: true);
        giantCanvasPlan.SafeMaxX.Should().Be(BoxNmsCore.SafeFixedPointDrawLimit);
        giantCanvasPlan.SafeMaxY.Should().Be(BoxNmsCore.SafeFixedPointDrawLimit);
        foreach (var box in giantCanvasPlan.KeptBoxes.Concat(giantCanvasPlan.SuppressedBoxes))
        {
            box.LabelX.Should().BeInRange(-BoxNmsCore.SafeFixedPointDrawLimit, BoxNmsCore.SafeFixedPointDrawLimit);
            box.LabelY.Should().BeInRange(-BoxNmsCore.SafeFixedPointDrawLimit, BoxNmsCore.SafeFixedPointDrawLimit);
            foreach (var seg in box.Segments)
            {
                seg.X1.Should().BeInRange(-BoxNmsCore.SafeFixedPointDrawLimit, BoxNmsCore.SafeFixedPointDrawLimit);
                seg.Y1.Should().BeInRange(-BoxNmsCore.SafeFixedPointDrawLimit, BoxNmsCore.SafeFixedPointDrawLimit);
                seg.X2.Should().BeInRange(-BoxNmsCore.SafeFixedPointDrawLimit, BoxNmsCore.SafeFixedPointDrawLimit);
                seg.Y2.Should().BeInRange(-BoxNmsCore.SafeFixedPointDrawLimit, BoxNmsCore.SafeFixedPointDrawLimit);
            }
        }

        // 3. ShowSuppressed = false 时不生成被抑制框图元
        var hideSuppressedPlan = BoxNmsCore.BuildOverlayPlan(200, 150, in outcome, showSuppressed: false);
        hideSuppressedPlan.SuppressedBoxes.Should().BeEmpty();
        hideSuppressedPlan.KeptBoxes.Should().HaveCount(2);
    }

    [Fact]
    public void ComputeIoU_WithLargeBoxesWhoseUnionWouldOverflowDouble_ShouldNormalizeAndSuppressCorrectly()
    {
        var iou = BoxNmsCore.ComputeIoU(
            0.0, 0.0, 1.2e154, 1.2e154,
            3.6e153, 0.0, 1.2e154, 1.2e154);
        iou.Should().BeApproximately(0.7 / 1.3, 1e-12);

        var boxes = new[]
        {
            new BoxNmsInputBox("obj", 0.9, 0.0, 0.0, 1.2e154, 1.2e154, 0),
            new BoxNmsInputBox("obj", 0.8, 3.6e153, 0.0, 1.2e154, 1.2e154, 1)
        };
        var parameters = new BoxNmsParameters(0.45, 0.1, 10, ShowSuppressed: false, ClassAgnostic: false);
        BoxNmsCore.TryRunNms(boxes, in parameters, out var outcome, out var error)
            .Should().BeTrue(error);
        outcome.KeptCount.Should().Be(1);
        outcome.IouSuppressedCount.Should().Be(1);
    }

    private static Operator CreateOperator(Dictionary<string, object?> parameters)
    {
        var op = new Operator("BoxNms", OperatorType.BoxNms, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
