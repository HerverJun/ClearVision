using System.Collections;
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
using Xunit;
using DetectionResult = ClearVision.Product.Core.ValueObjects.DetectionResult;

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
public sealed class BoundingBoxFilterCoreTests
{
    [Fact]
    public void OperatorMetadata_ShouldDeclareVersion110DependenciesSingleCnfRulesAndImageContractProvider()
    {
        var operatorType = typeof(BoundingBoxFilterOperator);

        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");
        meta.DisplayName.Should().Be("候选框筛选");
        meta.CategoryId.Should().Be(OperatorCategoryId.DataProcessing);

        var contractAttr = operatorType.GetCustomAttribute<OperatorImageContractProviderAttribute>(inherit: false);
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(BoundingBoxFilterImageContractProvider));

        var dependencyTypes = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Where(attr => attr.DependencyType != null)
            .Select(attr => attr.DependencyType!)
            .ToArray();
        dependencyTypes.Should().Contain(
        [
            typeof(BoundingBoxFilterCore),
            typeof(BoundingBoxFilterImageContractProvider),
            typeof(OperatorImageDepthHelper),
            typeof(ImageInputRuntimeContractEvaluator)
        ]);

        var rules = operatorType
            .GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToArray();
        rules.Should().HaveCount(7);
        rules.Select(r => r.Parameter.ToLowerInvariant()).Should().OnlyHaveUniqueItems();

        rules.Single(r => r.Parameter == "MinArea").DisabledWhenAll.Should().Equal("FilterMode!=Area");
        rules.Single(r => r.Parameter == "MaxArea").DisabledWhenAll.Should().Equal("FilterMode!=Area");
        rules.Single(r => r.Parameter == "TargetClasses").DisabledWhenAll.Should().Equal("FilterMode!=Class");
        rules.Single(r => r.Parameter == "RegionX").DisabledWhenAll.Should().Equal("FilterMode!=Region");
        rules.Single(r => r.Parameter == "RegionY").DisabledWhenAll.Should().Equal("FilterMode!=Region");
        rules.Single(r => r.Parameter == "RegionW").DisabledWhenAll.Should().Equal("FilterMode!=Region");
        rules.Single(r => r.Parameter == "RegionH").DisabledWhenAll.Should().Equal("FilterMode!=Region");

        var metadata = new OperatorFactory().GetMetadata(OperatorType.BoxFilter)!;
        metadata.InputPorts.Select(p => p.Name).Should().Equal("Detections", "Image");
        metadata.OutputPorts.Select(p => p.Name).Should().Equal("Detections", "Image", "Count");
    }

    [Fact]
    public void ImageContractProvider_ShouldGenerate28ExactVariantsWithZeroUnknownAndNoMinMax()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.BoxFilter)!;
        metadata.ImageInputContracts.Select(c => c.InputPort).Should().Equal("Image");

        var contract = metadata.ImageInputContracts.Single();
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
                !string.IsNullOrWhiteSpace(v.FailureCode));
        allowed.Where(v => v.Depth == "CV_32F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == BoundingBoxFilterCore.FailureCodeNonFiniteInput);

        contract.Variants.Where(v => v.Channels == 2 && v.Depth is "CV_8U" or "CV_16U" or "CV_32F")
            .Should().HaveCount(3)
            .And.OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.Verification == ImageContractVerification.VerifiedRejection &&
                v.FailureCode == BoundingBoxFilterCore.FailureCodeChannelsUnsupported);

        contract.Variants.Where(v => v.Depth is "CV_8S" or "CV_16S" or "CV_32S" or "CV_64F")
            .Should().HaveCount(16)
            .And.OnlyContain(v =>
                v.Admission == ImageContractAdmission.Rejected &&
                v.Verification == ImageContractVerification.VerifiedRejection &&
                v.FailureCode == BoundingBoxFilterCore.FailureCodeDepthUnsupported);
    }

    [Theory]
    [InlineData("Class")]
    [InlineData("Region")]
    [InlineData("Score")]
    public void ValidateParameters_WhenInactiveModeHasDirtyAreaParameters_ShouldIsolateAndSucceed(string activeMode)
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["FilterMode"] = activeMode,
            ["MinArea"] = 500,
            ["MaxArea"] = 10,
            ["TargetClasses"] = string.Empty,
            ["RegionX"] = "not-an-int",
            ["RegionW"] = "invalid"
        });

        // Region mode validates its own region params, so skip dirty region check when Region is active.
        if (activeMode == "Region")
        {
            op.Parameters.RemoveAll(p => p.Name is "RegionX" or "RegionW");
        }

        BoundingBoxFilterCore.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithEmptyTargetClassesInClassMode_ShouldBeValid()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["FilterMode"] = "Class",
            ["TargetClasses"] = ""
        });

        BoundingBoxFilterCore.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("FilterMode", "UnknownMode")]
    [InlineData("MinScore", -0.01)]
    [InlineData("MinScore", 1.01)]
    [InlineData("MinScore", "NaN")]
    [InlineData("MinScore", "Infinity")]
    [InlineData("MinScore", "0,5")]
    [InlineData("MinScore", true)]
    [InlineData("MinArea", -1)]
    [InlineData("MaxArea", -1)]
    [InlineData("MinArea", "1,000")]
    [InlineData("MinArea", true)]
    public void ValidateParameters_WithInvalidActiveParameters_ShouldFailClosed(string paramName, object value)
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["FilterMode"] = "Area",
            [paramName] = value
        });

        BoundingBoxFilterCore.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithDuplicateParameterNames_ShouldFailClosed()
    {
        var op = new Operator("BoxFilter", OperatorType.BoxFilter, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "MinScore", "MinScore", string.Empty, "double", 0.2));
        op.AddParameter(new Parameter(Guid.NewGuid(), "minscore", "minscore", string.Empty, "double", 0.3));

        var validation = BoundingBoxFilterCore.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Contain(e => e.Contains("Duplicate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExecuteAsync_WithLargeBoundingBox_ShouldNotOverflowAreaComparison()
    {
        // 60000 * 60000 = 3_600_000_000 > int.MaxValue (2_147_483_647)
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["FilterMode"] = "Area",
            ["MinArea"] = 3_000_000_000.0,
            ["MaxArea"] = 4_000_000_000.0
        });

        var largeBox = new DetectionResult("panel", 0.9f, 0, 0, 60000, 60000);
        var smallBox = new DetectionResult("noise", 0.9f, 0, 0, 100, 100);
        var executor = new BoundingBoxFilterOperator(NullLogger<BoundingBoxFilterOperator>.Instance);

        var result = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["detections"] = new DetectionList([largeBox, smallBox])
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Count"].Should().Be(1);
        var kept = result.OutputData["Detections"].Should().BeOfType<DetectionList>().Subject;
        kept.Detections.Single().Label.Should().Be("panel");
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyTargetClassesInClassMode_ShouldKeepAllClasses()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["FilterMode"] = "Class",
            ["TargetClasses"] = ""
        });
        var executor = new BoundingBoxFilterOperator(NullLogger<BoundingBoxFilterOperator>.Instance);

        var result = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Detections"] = new DetectionList(
            [
                new DetectionResult("a", 0.9f, 0, 0, 10, 10),
                new DetectionResult("b", 0.8f, 20, 20, 10, 10)
            ])
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Count"].Should().Be(2);
    }

    [Fact]
    public void TryParseDetectionList_ShouldSupportSingleDetectionDictionaryAndJsonElement()
    {
        var single = new DetectionResult("wire", 0.8f, 1, 2, 10, 20);
        BoundingBoxFilterCore.TryParseDetectionList(single, out var fromSingle, out var err1).Should().BeTrue(err1);
        fromSingle.Should().ContainSingle();

        IReadOnlyDictionary<string, object> roDict = new Dictionary<string, object>
        {
            ["X"] = 5.0,
            ["Y"] = 6.0,
            ["Width"] = 12.0,
            ["Height"] = 15.0,
            ["Confidence"] = 0.75,
            ["Label"] = "pin"
        };
        BoundingBoxFilterCore.TryParseDetectionList(roDict, out var fromRoDict, out var err2).Should().BeTrue(err2);
        fromRoDict.Single().Label.Should().Be("pin");

        using var doc = JsonDocument.Parse("[{\"X\":1,\"Y\":2,\"Width\":3,\"Height\":4,\"Score\":0.9,\"ClassName\":\"chip\"}]");
        BoundingBoxFilterCore.TryParseDetectionList(doc.RootElement, out var fromJson, out var err3).Should().BeTrue(err3);
        fromJson.Single().Label.Should().Be("chip");
        fromJson.Single().Confidence.Should().BeApproximately(0.9f, 1e-6f);
    }

    [Theory]
    [InlineData(float.NaN, 0f, 10f, 10f, 0.9f)]
    [InlineData(0f, float.PositiveInfinity, 10f, 10f, 0.9f)]
    [InlineData(0f, 0f, -5f, 10f, 0.9f)]
    [InlineData(0f, 0f, 10f, -1f, 0.9f)]
    [InlineData(0f, 0f, 10f, 10f, float.NaN)]
    [InlineData(0f, 0f, 10f, 10f, float.NegativeInfinity)]
    public void TryParseDetectionList_WithNonFiniteOrNegativeDimensions_ShouldFailClosed(
        float x, float y, float w, float h, float score)
    {
        var list = new DetectionList([new DetectionResult("bad", score, x, y, w, h)]);
        BoundingBoxFilterCore.TryParseDetectionList(list, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryClipRectToSafeViewport_ShouldClampHugeCoordinatesWithin16384()
    {
        BoundingBoxFilterCore.TryClipRectToSafeViewport(
            -50000, -40000, 100000, 100000, 20000, 20000, out var clipped).Should().BeTrue();

        clipped.X.Should().BeInRange(0, BoundingBoxFilterCore.SafeFixedPointDrawLimit);
        clipped.Y.Should().BeInRange(0, BoundingBoxFilterCore.SafeFixedPointDrawLimit);
        (clipped.X + clipped.Width).Should().BeLessThanOrEqualTo(BoundingBoxFilterCore.SafeFixedPointDrawLimit);
        (clipped.Y + clipped.Height).Should().BeLessThanOrEqualTo(BoundingBoxFilterCore.SafeFixedPointDrawLimit);
        clipped.LabelX.Should().BeInRange(0, BoundingBoxFilterCore.SafeFixedPointDrawLimit);
        clipped.LabelY.Should().BeInRange(0, BoundingBoxFilterCore.SafeFixedPointDrawLimit);

        // Completely outside safe viewport
        BoundingBoxFilterCore.TryClipRectToSafeViewport(
            30000, 30000, 100, 100, 40000, 40000, out _).Should().BeFalse();
    }

    [Fact]
    public void BuildVisualizationDetections_ShouldSuppressOverlappingAndKeepHighScore()
    {
        var detections = new List<DetectionResult>
        {
            new("wire", 0.95f, 10, 10, 40, 40),
            new("wire", 0.85f, 12, 12, 40, 40),
            new("wire", 0.24f, 60, 60, 20, 20),
            new("wire", 0.90f, 100, 100, 20, 20)
        };

        var result = BoundingBoxFilterCore.BuildVisualizationDetections(detections, 0.0);
        result.Should().HaveCount(2);
        result.Select(d => d.Confidence).Should().BeEquivalentTo([0.95f, 0.90f]);
    }

    [Fact]
    public async Task ExecuteAsync_WithRegionZeroWidthOrHeight_ShouldReturnEmptyResult()
    {
        var op = CreateOperator(new Dictionary<string, object?>
        {
            ["FilterMode"] = "Region",
            ["RegionX"] = 10,
            ["RegionY"] = 10,
            ["RegionW"] = 0,
            ["RegionH"] = 20
        });
        var executor = new BoundingBoxFilterOperator(NullLogger<BoundingBoxFilterOperator>.Instance);

        var result = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Detections"] = new DetectionList([new DetectionResult("a", 0.9f, 10, 10, 5, 5)])
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Count"].Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithLegacyArrayListContainingInvalidItem_ShouldFailClosed()
    {
        var op = CreateOperator(new Dictionary<string, object?>());
        var detections = new ArrayList { "invalid-item" };
        var executor = new BoundingBoxFilterOperator(NullLogger<BoundingBoxFilterOperator>.Instance);

        var result = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Detections"] = detections
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Detections");
    }

    private static Operator CreateOperator(Dictionary<string, object?> parameters)
    {
        var op = new Operator("BoundingBoxFilter", OperatorType.BoxFilter, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }
}
