using System.Collections;
using System.Reflection;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;
using Xunit;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Data, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "data-platform", Suites = "DataProcessingPhase1;DataProcessingPhase2")]

public class BoundingBoxFilterOperatorTests
{
    private readonly BoundingBoxFilterOperator _operator;

    public BoundingBoxFilterOperatorTests()
    {
        _operator = new BoundingBoxFilterOperator(Substitute.For<ILogger<BoundingBoxFilterOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeBoxFilter()
    {
        Assert.Equal(OperatorType.BoxFilter, _operator.OperatorType);
    }

    [Fact]
    public async Task ExecuteAsync_WithClassFilter_ShouldReturnTargetClassOnly()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FilterMode", "Class" },
            { "TargetClasses", "defect" }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("defect", 0.9f, 10, 10, 20, 20),
            new DetectionResult("ok", 0.8f, 40, 40, 20, 20)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.OutputData);
        Assert.Equal(1, (int)result.OutputData!["Count"]);
    }

    [Fact]
    public void ValidateParameters_WithInvalidMode_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "FilterMode", "Invalid" } });

        var validation = _operator.ValidateParameters(op);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidMode_ShouldFailAtRuntime()
    {
        var op = CreateOperator(new Dictionary<string, object> { { "FilterMode", "Invalid" } });
        var detections = new DetectionList(new[]
        {
            new DetectionResult("defect", 0.9f, 10, 10, 20, 20)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("FilterMode");
    }

    [Fact]
    public void ValidateParameters_WithMinAreaGreaterThanMaxArea_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "MinArea", 100 },
            { "MaxArea", 10 }
        });

        var validation = _operator.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Contain(error => error.Contains("MinArea", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExecuteAsync_WithRegionFilter_ShouldUseDoubleCenterAndRightBottomExclusiveBoundary()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FilterMode", "Region" },
            { "RegionX", 10 },
            { "RegionY", 10 },
            { "RegionW", 20 },
            { "RegionH", 20 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("in-left-top", 0.9f, 9.6f, 9.6f, 1f, 1f),   // center (10.1, 10.1), include
            new DetectionResult("in-near-right", 0.9f, 28.6f, 10f, 1f, 1f), // center (29.1, 10.5), include
            new DetectionResult("out-right", 0.9f, 29.5f, 10f, 1f, 1f),      // center (30.0, 10.5), exclude
            new DetectionResult("out-bottom", 0.9f, 10f, 29.5f, 1f, 1f)      // center (10.5, 30.0), exclude
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Count"].Should().Be(2);
        var kept = result.OutputData["Detections"].Should().BeOfType<DetectionList>().Subject;
        kept.Detections.Select(d => d.Label).Should().Contain(new[] { "in-left-top", "in-near-right" });
        kept.Detections.Select(d => d.Label).Should().NotContain(new[] { "out-right", "out-bottom" });
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyNonGenericCollection_ShouldReturnSuccessAndEmptyResult()
    {
        var op = CreateOperator(new Dictionary<string, object>());
        var detections = new ArrayList();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { { "Detections", detections } });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Count"].Should().Be(0);
        result.OutputData["Detections"].Should().BeOfType<DetectionList>().Subject.Count.Should().Be(0);
    }

    [Fact]
    public void BuildVisualizationDetections_ShouldApplyPreviewNmsForImageOutput()
    {
        var method = typeof(BoundingBoxFilterOperator).GetMethod(
            "BuildVisualizationDetections",
            BindingFlags.Static | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var detections = new List<DetectionResult>
        {
            new("wire", 0.95f, 10, 10, 40, 40),
            new("wire", 0.85f, 12, 12, 40, 40),
            new("wire", 0.24f, 60, 60, 20, 20),
            new("wire", 0.90f, 100, 100, 20, 20)
        };

        var result = method!.Invoke(null, new object?[] { detections, 0.0d });

        result.Should().BeAssignableTo<IEnumerable<DetectionResult>>();
        result.As<IEnumerable<DetectionResult>>().Should().HaveCount(2);
    }

    [Fact]
    public async Task ExecuteAsync_WithImageAndNoKeptBoxes_ShouldStillRenderIncomingPreviewDetections()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FilterMode", "Score" },
            { "MinScore", 0.99 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("wire", 0.9f, 10, 10, 20, 20)
        });

        using var sourceMat = new Mat(80, 80, MatType.CV_8UC3, Scalar.All(0));
        var inputImage = new ImageWrapper(sourceMat.Clone());
        var sourceBytes = inputImage.GetBytes();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Detections", detections },
            { "Image", inputImage }
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Count"].Should().Be(0);
        result.OutputData["ReceivedCount"].Should().Be(1);
        result.OutputData["ReceivedVisualizationCount"].Should().Be(1);
        result.OutputData["Image"].Should().BeOfType<ImageWrapper>();

        var previewImage = (ImageWrapper)result.OutputData["Image"];
        previewImage.GetBytes().Should().NotEqual(sourceBytes);
    }

    [Fact]
    public async Task ExecuteAsync_WithoutImage_ShouldNotEmitVisualizationMetadata()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FilterMode", "Score" },
            { "MinScore", 0.5 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("wire", 0.9f, 10, 10, 20, 20)
        });

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Detections", detections }
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData!.ContainsKey("ReceivedVisualizationCount").Should().BeFalse();
        result.OutputData.ContainsKey("VisualizationCount").Should().BeFalse();
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("BoundingBoxFilter", OperatorType.BoxFilter, 0, 0);

        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    [Theory]
    [InlineData("CV_8UC1")]
    [InlineData("CV_8UC3")]
    [InlineData("CV_8UC4")]
    [InlineData("CV_16UC1")]
    [InlineData("CV_16UC3")]
    [InlineData("CV_16UC4")]
    [InlineData("CV_32FC1")]
    [InlineData("CV_32FC3")]
    [InlineData("CV_32FC4")]
    public async Task ExecuteAsync_WithSupportedVisualizationImageLayouts_ShouldEmitBgr8Canvas(string matTypeName)
    {
        var matType = matTypeName switch
        {
            "CV_8UC1" => MatType.CV_8UC1,
            "CV_8UC3" => MatType.CV_8UC3,
            "CV_8UC4" => MatType.CV_8UC4,
            "CV_16UC1" => MatType.CV_16UC1,
            "CV_16UC3" => MatType.CV_16UC3,
            "CV_16UC4" => MatType.CV_16UC4,
            "CV_32FC1" => MatType.CV_32FC1,
            "CV_32FC3" => MatType.CV_32FC3,
            "CV_32FC4" => MatType.CV_32FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(matTypeName), matTypeName, null)
        };

        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FilterMode", "Score" },
            { "MinScore", 0.5 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("wire", 0.9f, 10, 10, 20, 20)
        });

        using var sourceMat = new Mat(64, 64, matType, Scalar.All(100));
        using var inputImage = new ImageWrapper(sourceMat.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Detections", detections },
            { "Image", inputImage }
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Count"].Should().Be(1);
        var outputImage = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.GetMat().Type().Should().Be(MatType.CV_8UC3);
        outputImage.GetMat().Width.Should().Be(64);
        outputImage.GetMat().Height.Should().Be(64);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloat32Image_ShouldFailClosed()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FilterMode", "Score" },
            { "MinScore", 0.5 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("wire", 0.9f, 10, 10, 20, 20)
        });

        using var sourceMat = new Mat(32, 32, MatType.CV_32FC1, Scalar.All(1.0));
        sourceMat.Set(5, 5, float.NaN);
        using var inputImage = new ImageWrapper(sourceMat.Clone());

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "Detections", detections },
            { "Image", inputImage }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(BoundingBoxFilterCore.FailureCodeNonFiniteInput);
    }

    [Fact]
    public async Task ExecuteAsync_WithHugeCoordinatesAndCaseInsensitiveKeys_ShouldRenderSafelyAndNormalizeKeys()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            { "FilterMode", "Region" },
            { "RegionX", -50000 },
            { "RegionY", -50000 },
            { "RegionW", 100000 },
            { "RegionH", 100000 }
        });

        var detections = new DetectionList(new[]
        {
            new DetectionResult("huge", 0.95f, -30000, -30000, 60000, 60000)
        });

        using var sourceMat = new Mat(80, 80, MatType.CV_8UC3, Scalar.All(0));
        using var inputImage = new ImageWrapper(sourceMat.Clone());

        var inputs = new Dictionary<string, object>
        {
            { "detections", detections },
            { "image", inputImage }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        inputs.ContainsKey("Detections").Should().BeTrue();
        inputs.ContainsKey("detections").Should().BeFalse();
        inputs.ContainsKey("Image").Should().BeTrue();
        inputs.ContainsKey("image").Should().BeFalse();
        result.OutputData!["Count"].Should().Be(1);
    }
}
