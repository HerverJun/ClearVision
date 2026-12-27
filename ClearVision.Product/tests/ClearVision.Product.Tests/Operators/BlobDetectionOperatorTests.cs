using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Detection, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class BlobDetectionOperatorTests
{
    private readonly BlobDetectionOperator _operator;

    public BlobDetectionOperatorTests()
    {
        _operator = new BlobDetectionOperator(Substitute.For<ILogger<BlobDetectionOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeBlobAnalysis()
    {
        _operator.OperatorType.Should().Be(OperatorType.BlobAnalysis);
    }

    [Fact]
    public void Metadata_ShouldDescribeBlobListsWithoutContourOrAnyMasquerading()
    {
        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(OperatorType.BlobAnalysis)!;
        var labelingMetadata = factory.GetMetadata(OperatorType.BlobLabeling)!;

        metadata.OutputPorts.Should().ContainSingle(port =>
            port.Name == "Blobs" &&
            port.DataType == PortDataType.BlobList &&
            port.Description!.Contains("不是 Contour 或 Region", StringComparison.Ordinal));
        metadata.OutputPorts.Should().ContainSingle(port =>
            port.Name == "BlobFeatures" &&
            port.DataType == PortDataType.BlobFeatureList &&
            port.Description!.Contains("不是轮廓或像素区域", StringComparison.Ordinal));
        metadata.OutputPorts.Should().ContainSingle(port =>
            port.Name == "BlobCount" && port.DataType == PortDataType.Integer);
        metadata.OutputPorts.Single(port => port.Name == "Blobs").DataType.Should().NotBe(PortDataType.Contour);
        metadata.OutputPorts.Single(port => port.Name == "BlobFeatures").DataType.Should().NotBe(PortDataType.Any);
        labelingMetadata.InputPorts.Should().ContainSingle(port =>
            port.Name == "Blobs" && port.DataType == PortDataType.BlobList);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("White", false, 0)]
    [InlineData("Black", false, 0)]
    [InlineData("Black", true, 1)]
    public async Task ExecuteAsync_WithWhiteBackground_CountsOnlyActualForeground(string color, bool hasBlackSquare, int expected)
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Color", color, "enum"));
        using var mat = new Mat(64, 64, MatType.CV_8UC1, Scalar.White);
        if (hasBlackSquare)
        {
            Cv2.Rectangle(mat, new Rect(10, 10, 20, 20), Scalar.Black, -1);
        }
        using var image = new ImageWrapper(mat.Clone());
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(expected);
        result.OutputData["Blobs"].Should().BeAssignableTo<System.Collections.ICollection>().Which.Count.Should().Be(expected);
        result.OutputData.Should().ContainKey("Image");
    }

    [Theory]
    [InlineData(null, "彩色图像")]
    [InlineData(80, "尺寸一致")]
    [InlineData(64, null)]
    public async Task ExecuteAsync_WithHsvFilter_UsesAnAlignedColorImage(int? referenceSize, string? expectedError)
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("EnableColorFilter", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("SatLow", 200, "int"));
        using var mask = new Mat(64, 64, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mask, new Rect(10, 10, 20, 20), Scalar.White, -1);
        using var image = new ImageWrapper(mask.Clone());
        using var reference = referenceSize is int size
            ? new ImageWrapper(new Mat(size, size, MatType.CV_8UC3, Scalar.White))
            : null;
        var inputs = TestHelpers.CreateImageInputs(image);
        if (reference != null)
        {
            inputs["SourceImage"] = reference;
        }
        var result = await _operator.ExecuteAsync(op, inputs);

        if (expectedError != null)
        {
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain(expectedError);
        }
        else
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(0);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
        result.OutputData.Should().ContainKey("Blobs");
        result.OutputData.Should().ContainKey("BlobFeatures");
        result.OutputData.Should().ContainKey("BlobCount");
        result.OutputData!["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>();
        result.OutputData["BlobFeatures"].Should().BeOfType<List<Dictionary<string, object>>>()
            .Which.Should().BeEmpty("detailed features are opt-in but the output structure remains stable");
    }

    [Fact]
    public async Task ExecuteAsync_WithDetailedFeatures_ShouldKeepBlobResultsAndFeatureTableDistinct()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("OutputDetailedFeatures", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 10, "int"));

        using var image = TestHelpers.CreateShapeTestImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var blobs = result.OutputData!["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        var features = result.OutputData["BlobFeatures"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;

        Convert.ToInt32(result.OutputData["BlobCount"]).Should().Be(blobs.Count);
        features.Should().HaveCount(blobs.Count);
        features.Should().NotBeSameAs(blobs);
        features.Should().AllSatisfy(item =>
        {
            item.Should().ContainKeys("Id", "Area", "Circularity", "CenterX");
            item.Should().ContainKey("BlobId");
            item.Should().ContainKey("Features");
            item["Features"].Should().BeOfType<Dictionary<string, object>>();
        });
        features[0].Should().NotBeSameAs(blobs[0]);
        Convert.ToInt32(features[0]["Id"]).Should().Be(Convert.ToInt32(blobs[0]["Id"]));
        Convert.ToInt32(features[0]["BlobId"]).Should().Be(Convert.ToInt32(blobs[0]["Id"]));

        var nestedFeatures = features[0]["Features"].Should().BeOfType<Dictionary<string, object>>().Subject;
        foreach (var field in new[] { "Area", "Circularity", "CenterX" })
        {
            Convert.ToDouble(features[0][field]).Should().Be(Convert.ToDouble(nestedFeatures[field]));
        }

        blobs.Should().OnlyContain(item =>
            item.ContainsKey("Id") && item.ContainsKey("Area") && item.ContainsKey("Width") && item.ContainsKey("Height"));
    }

    [Fact]
    public async Task ExecuteAsync_WithDetailedFeatures_ShouldExposeLegacyPathsToJsonExtractor()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("OutputDetailedFeatures", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 10, "int"));

        using var image = TestHelpers.CreateShapeTestImage();
        var blobResult = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        blobResult.IsSuccess.Should().BeTrue(blobResult.ErrorMessage);
        var features = blobResult.OutputData!["BlobFeatures"]
            .Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        features.Should().NotBeEmpty();

        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["BlobFeatures"] = features
        });
        var extractor = new JsonExtractorOperator(Substitute.For<ILogger<JsonExtractorOperator>>());

        foreach (var field in new[] { "Area", "Circularity", "CenterX" })
        {
            var extractOp = new Operator($"extract-{field}", OperatorType.JsonExtractor, 0, 0);
            extractOp.AddParameter(TestHelpers.CreateParameter("JsonPath", $"$.BlobFeatures[0].{field}", "string"));
            extractOp.AddParameter(TestHelpers.CreateParameter("OutputType", "Double", "string"));

            var extracted = await extractor.ExecuteAsync(extractOp, new Dictionary<string, object> { ["Json"] = json });

            extracted.IsSuccess.Should().BeTrue(extracted.ErrorMessage);
            Convert.ToDouble(extracted.OutputData!["Value"])
                .Should().Be(Convert.ToDouble(features[0][field]), because: $"the legacy path for {field} must remain readable");
        }

        var nestedOp = new Operator("extract-nested-area", OperatorType.JsonExtractor, 0, 0);
        nestedOp.AddParameter(TestHelpers.CreateParameter("JsonPath", "$.BlobFeatures[0].Features.Area", "string"));
        nestedOp.AddParameter(TestHelpers.CreateParameter("OutputType", "Double", "string"));
        var nestedExtracted = await extractor.ExecuteAsync(nestedOp, new Dictionary<string, object> { ["Json"] = json });

        nestedExtracted.IsSuccess.Should().BeTrue(nestedExtracted.ErrorMessage);
        Convert.ToDouble(nestedExtracted.OutputData!["Value"])
            .Should().Be(Convert.ToDouble(features[0]["Area"]));
    }

    [Fact]
    public async Task ExecuteAsync_WithDetailedFeaturesDisabled_ShouldAlwaysReturnEmptyFeatureList()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("OutputDetailedFeatures", false, "bool"));

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var image = TestHelpers.CreateShapeTestImage();
            var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData.Should().ContainKey("BlobFeatures");
            result.OutputData!["BlobFeatures"]
                .Should().BeOfType<List<Dictionary<string, object>>>()
                .Which.Should().BeEmpty();
        }
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepOnlyBlobWithinMaxArea_AndCountOnlyFilteredBlobs()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 200, "int"));

        using var image = CreateTwoAreaBlobImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);
        var blobs = result.OutputData["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        blobs.Should().ContainSingle();
        Convert.ToInt32(blobs[0]["Area"]).Should().Be(100);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepBlobWhenMaxAreaEqualsItsArea()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 100, "int"));

        using var image = CreateTwoAreaBlobImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);
        Convert.ToInt32(((List<Dictionary<string, object>>)result.OutputData["Blobs"])[0]["Area"]).Should().Be(100);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldKeepBlobWhenMinAreaEqualsItsArea()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));

        using var image = CreateTwoAreaBlobImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(2);
        ((List<Dictionary<string, object>>)result.OutputData["Blobs"])
            .Select(blob => Convert.ToInt32(blob["Area"]))
            .Should().Contain(100);
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(101, 100)]
    public void ValidateParameters_ShouldKeepExistingStrictMinAreaLessThanMaxAreaContract(int minArea, int maxArea)
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", minArea, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", maxArea, "int"));

        var validation = _operator.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_FeatureFilter_ShouldTreatEmptyAsNoFilter_AndApplyValidExpressions()
    {
        var emptyFilter = new Operator("empty", OperatorType.BlobAnalysis, 0, 0);
        emptyFilter.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        emptyFilter.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));
        emptyFilter.AddParameter(TestHelpers.CreateParameter("FeatureFilter", string.Empty, "string"));
        OperatorExecutionOutput emptyResult;
        using (var image = CreateTwoAreaBlobImage())
        {
            emptyResult = await _operator.ExecuteAsync(emptyFilter, TestHelpers.CreateImageInputs(image));
        }

        emptyResult.IsSuccess.Should().BeTrue(emptyResult.ErrorMessage);
        Convert.ToInt32(emptyResult.OutputData!["BlobCount"]).Should().Be(2);

        var passingFilter = new Operator("passing", OperatorType.BlobAnalysis, 0, 0);
        passingFilter.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        passingFilter.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));
        passingFilter.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "Area >= 100", "string"));
        OperatorExecutionOutput passingResult;
        using (var image = CreateTwoAreaBlobImage())
        {
            passingResult = await _operator.ExecuteAsync(passingFilter, TestHelpers.CreateImageInputs(image));
        }

        passingResult.IsSuccess.Should().BeTrue(passingResult.ErrorMessage);
        Convert.ToInt32(passingResult.OutputData!["BlobCount"]).Should().Be(2);

        var rejectingFilter = new Operator("rejecting", OperatorType.BlobAnalysis, 0, 0);
        rejectingFilter.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        rejectingFilter.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));
        rejectingFilter.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "Area > 1000", "string"));
        OperatorExecutionOutput rejectingResult;
        using (var image = CreateTwoAreaBlobImage())
        {
            rejectingResult = await _operator.ExecuteAsync(rejectingFilter, TestHelpers.CreateImageInputs(image));
        }

        rejectingResult.IsSuccess.Should().BeTrue(rejectingResult.ErrorMessage);
        Convert.ToInt32(rejectingResult.OutputData!["BlobCount"]).Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_FeatureFilter_ShouldReturnClearFailureForInvalidExpression()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "Area >", "string"));

        using var image = CreateTwoAreaBlobImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("FeatureFilter 表达式无效");
        result.ErrorMessage.Should().Contain("Area >= 100");
    }

    [Fact]
    public async Task ExecuteAsync_FeatureFilter_InvalidSyntax_ShouldFailForBlankImage()
    {
        var op = new Operator("blank-invalid", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "Area >", "string"));

        using var image = new Mat(100, 100, MatType.CV_8UC1, Scalar.Black);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(image)));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("表达式意外结束");
    }

    [Fact]
    public async Task ExecuteAsync_FeatureFilter_InvalidSyntax_ShouldFailWhenMaxAreaExcludesAllBlobs()
    {
        var op = new Operator("excluded-invalid", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 50, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "Area >", "string"));

        using var image = CreateTwoAreaBlobImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("表达式意外结束");
    }

    [Fact]
    public async Task ExecuteAsync_FeatureFilter_UnknownField_ShouldFailForBlankImage()
    {
        var op = new Operator("blank-unknown-field", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "UnknownField > 1", "string"));

        using var image = new Mat(100, 100, MatType.CV_8UC1, Scalar.Black);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(image)));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("未知 FeatureFilter 字段");
    }

    [Fact]
    public async Task ExecuteAsync_FeatureFilter_ValidExpression_ShouldSucceedWithZeroBlobs()
    {
        var op = new Operator("blank-valid", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "Area >= 1 && Width > 0", "string"));

        using var image = new Mat(100, 100, MatType.CV_8UC1, Scalar.Black);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(image)));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_FeatureFilter_ValidExpression_ShouldKeepNormalBlobResults()
    {
        var op = new Operator("normal-valid", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 0, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 1000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "Area >= 100 && Width > 0", "string"));

        using var image = CreateTwoAreaBlobImage();
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(2);
        result.OutputData["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Which.Should().HaveCount(2);
    }

    [Fact]
    public void Metadata_FeatureFilter_ShouldBeOptionalAndDocumentSupportedFields()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.BlobAnalysis)!;
        var featureFilter = metadata.Parameters.Single(parameter => parameter.Name == "FeatureFilter");

        featureFilter.DisplayName.Should().Be("特征过滤表达式");
        featureFilter.IsRequired.Should().BeFalse();
        featureFilter.Description.Should().ContainAll("Area", "Circularity", "CenterX", "HoleCount", "Area >= 100");
    }

    [Fact]
    public async Task ExecuteAsync_WithMinRectangularity_ShouldFilterOutRoundBlobs()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinRectangularity", 0.9, "double"));

        using var image = TestHelpers.CreateShapeTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);

        var blobs = result.OutputData["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        blobs.Should().HaveCount(1);
        Convert.ToDouble(blobs[0]["Rectangularity"]).Should().BeGreaterThan(0.9);
    }

    [Fact]
    public async Task ExecuteAsync_WithSyntheticCircle_ShouldHaveHighCircularity()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 300000, "int"));

        using var mat = new Mat(512, 512, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(mat, new Point(256, 256), 200, Scalar.White, -1);

        var inputs = TestHelpers.CreateImageInputs(new ImageWrapper(mat));
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);

        var blobs = result.OutputData["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        Convert.ToDouble(blobs[0]["Circularity"]).Should().BeGreaterThan(0.99);
    }

    [Fact]
    public async Task ExecuteAsync_WithSyntheticRectangle_ShouldHaveHighRectangularity()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);

        using var mat = new Mat(512, 512, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(156, 206, 200, 100), Scalar.White, -1);

        var inputs = TestHelpers.CreateImageInputs(new ImageWrapper(mat));
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);

        var blobs = result.OutputData["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        Convert.ToDouble(blobs[0]["Rectangularity"]).Should().BeGreaterThan(0.95);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowIntensityBackground_ShouldNotTreatAllNonZeroPixelsAsForeground()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 10000, "int"));

        using var mat = new Mat(256, 256, MatType.CV_8UC1, new Scalar(10));
        Cv2.Circle(mat, new Point(128, 128), 30, new Scalar(220), -1);

        var inputs = TestHelpers.CreateImageInputs(new ImageWrapper(mat));
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);

        var blobs = result.OutputData["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        blobs.Should().HaveCount(1);
        Convert.ToDouble(blobs[0]["Area"]).Should().BeLessThan(10000);
    }

    [Fact]
    public async Task ExecuteAsync_WithHueWrapAroundFilter_ShouldDetectRedAcrossZeroBoundary()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 10000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("EnableColorFilter", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("HueLow", 170, "int"));
        op.AddParameter(TestHelpers.CreateParameter("HueHigh", 10, "int"));
        op.AddParameter(TestHelpers.CreateParameter("SatLow", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("SatHigh", 255, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ValLow", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ValHigh", 255, "int"));

        using var mat = new Mat(200, 200, MatType.CV_8UC3, Scalar.Black);
        Cv2.Circle(mat, new Point(60, 100), 24, new Scalar(0, 0, 255), -1);
        Cv2.Circle(mat, new Point(140, 100), 24, new Scalar(0, 255, 0), -1);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat)));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);

        var blobs = result.OutputData["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        Convert.ToDouble(blobs[0]["CenterX"]).Should().BeLessThan(100.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithMaskAndSourceImage_ShouldDetectFromMaskAndRenderOnSource()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 10, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 10000, "int"));

        using var mask = new Mat(100, 100, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mask, new Rect(30, 20, 20, 10), Scalar.White, -1);
        using var source = new Mat(100, 100, MatType.CV_8UC3, new Scalar(16, 32, 48));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(mask),
            ["SourceImage"] = new ImageWrapper(source)
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);

        var blobs = result.OutputData["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        Convert.ToDouble(blobs[0]["CenterX"]).Should().BeApproximately(39.5, 1.0);
        Convert.ToDouble(blobs[0]["CenterY"]).Should().BeApproximately(24.5, 1.0);

        var outputImage = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.Width.Should().Be(100);
        outputImage.Height.Should().Be(100);
        outputImage.Channels.Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptySourceImage_ShouldFallBackToInputImage()
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 10, "int"));

        using var mask = new Mat(80, 80, MatType.CV_8UC1, Scalar.Black);
        Cv2.Circle(mask, new Point(40, 40), 8, Scalar.White, -1);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(mask),
            ["SourceImage"] = new ImageWrapper(new Mat())
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);
        var outputImage = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outputImage.Width.Should().Be(80);
        outputImage.Height.Should().Be(80);
        outputImage.Channels.Should().Be(3);
    }

    [Theory]
    [InlineData("DynamicLocal")]
    [InlineData("DirectBinary")]
    [InlineData("Otsu")]
    public void ValidateParameters_WithValidSegmentationModesAndNewFields_ShouldBeValid(string mode)
    {
        var op = new Operator("test", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SegmentationMode", mode, "string"));
        op.AddParameter(TestHelpers.CreateParameter("BgKernelSize", 51, "int"));
        op.AddParameter(TestHelpers.CreateParameter("DynamicOffset", 18.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MorphOpenSize", 3, "int"));
        op.AddParameter(TestHelpers.CreateParameter("EnableWatershedSplit", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("WatershedMinPeakDistance", 17, "int"));
        op.AddParameter(TestHelpers.CreateParameter("WatershedDistRatio", 0.45, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinOrientedRectangularity", 0.85, "double"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "OrientedRectangularity >= 0.8 && AspectRatio >= 1.0", "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidSegmentationModeOrSyntax_ShouldBeInvalid()
    {
        var badModeOp = new Operator("bad-mode", OperatorType.BlobAnalysis, 0, 0);
        badModeOp.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "InvalidMode", "string"));
        _operator.ValidateParameters(badModeOp).IsValid.Should().BeFalse();

        var badFilterOp = new Operator("bad-filter", OperatorType.BlobAnalysis, 0, 0);
        badFilterOp.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "OrientedRectangularity >=", "string"));
        _operator.ValidateParameters(badFilterOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithDynamicLocalSegmentation_ShouldDetectSmallDefectsUnderIlluminationGradientAndRejectGoodPart()
    {
        var op = new Operator("dyn-local", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DynamicLocal", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Color", "Black", "string"));
        op.AddParameter(TestHelpers.CreateParameter("BgKernelSize", 45, "int"));
        op.AddParameter(TestHelpers.CreateParameter("DynamicOffset", 18.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MorphOpenSize", 3, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 20, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 2000, "int"));

        using var defectMat = new Mat(180, 240, MatType.CV_8UC1);
        using var goodMat = new Mat(180, 240, MatType.CV_8UC1);
        for (var y = 0; y < 180; y++)
        {
            for (var x = 0; x < 240; x++)
            {
                var bg = (byte)Math.Clamp(Math.Round(70.0 + (135.0 * x / 239.0)), 0, 255);
                defectMat.Set(y, x, bg);
                goodMat.Set(y, x, bg);
            }
        }

        Cv2.Circle(defectMat, new Point(55, 60), 5, new Scalar(55), -1);
        Cv2.Circle(defectMat, new Point(120, 120), 6, new Scalar(90), -1);
        Cv2.Circle(defectMat, new Point(190, 75), 5, new Scalar(130), -1);

        var defectRes = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(defectMat.Clone())));
        defectRes.IsSuccess.Should().BeTrue(defectRes.ErrorMessage);
        Convert.ToInt32(defectRes.OutputData!["BlobCount"]).Should().Be(3);

        var goodRes = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(goodMat.Clone())));
        goodRes.IsSuccess.Should().BeTrue(goodRes.ErrorMessage);
        Convert.ToInt32(goodRes.OutputData!["BlobCount"]).Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithWatershedSplitEnabled_ShouldSeparateTouchingCircularBlobs()
    {
        var op = new Operator("ws-split", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DirectBinary", "string"));
        op.AddParameter(TestHelpers.CreateParameter("EnableWatershedSplit", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("WatershedMinPeakDistance", 19, "int"));
        op.AddParameter(TestHelpers.CreateParameter("WatershedDistRatio", 0.45, "double"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 300, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 50000, "int"));

        using var mat = new Mat(140, 220, MatType.CV_8UC1, Scalar.Black);
        Cv2.Circle(mat, new Point(65, 70), 24, Scalar.White, -1);
        Cv2.Circle(mat, new Point(103, 70), 24, Scalar.White, -1);
        Cv2.Circle(mat, new Point(172, 70), 20, Scalar.White, -1);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat.Clone())));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_WithRotatedRectangleAndExcludeBorder_ShouldFilterByOrientedRectangularityAndDropBorderBlob()
    {
        var op = new Operator("obb-border", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DirectBinary", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ExcludeBorderBlobs", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("MinOrientedRectangularity", 0.88, "double"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "OrientedRectangularity >= 0.88 && AspectRatio > 1.8", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 50000, "int"));

        using var mat = new Mat(220, 240, MatType.CV_8UC1, Scalar.Black);
        // 1. 中心 45 度旋转矩形（传统 AABB Rectangularity 约 0.49，而 OrientedRectangularity > 0.92）
        var rRect = new RotatedRect(new Point2f(120, 110), new Size2f(70, 28), 45f);
        var pts = rRect.Points().Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))).ToArray();
        Cv2.FillConvexPoly(mat, pts, Scalar.White);

        // 2. 触碰左边界的截断矩形（应被 ExcludeBorderBlobs 剔除）
        Cv2.Rectangle(mat, new Rect(0, 40, 35, 16), Scalar.White, -1);

        // 3. 内部圆形（AspectRatio ~ 1.0 且 OrientedRectangularity ~ pi/4 = 0.785，应被 OBB 矩形度过滤掉）
        Cv2.Circle(mat, new Point(185, 175), 18, Scalar.White, -1);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat.Clone())));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);
        var blob = ((List<Dictionary<string, object>>)result.OutputData["Blobs"]).Single();
        Convert.ToDouble(blob["OrientedRectangularity"]).Should().BeGreaterThan(0.88);
        Convert.ToDouble(blob["Rectangularity"]).Should().BeLessThan(0.65);
        Convert.ToDouble(blob["AspectRatio"]).Should().BeGreaterThan(2.0);
    }

    [Fact]
    public async Task ExecuteAsync_WithDirectBinaryMaskAndGraySourceImage_ShouldMeasureExactReferenceMeanGray()
    {
        var op = new Operator("ref-gray", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DirectBinary", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 10, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 10000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FeatureFilter", "MeanGray >= 183.5 && MeanGray <= 184.5", "string"));

        using var mask = new Mat(64, 64, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mask, new Rect(16, 16, 20, 20), Scalar.White, -1);
        using var source8U = new Mat(64, 64, MatType.CV_8UC1, new Scalar(184));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(mask.Clone()),
            ["SourceImage"] = new ImageWrapper(source8U.Clone())
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);
        var blob = ((List<Dictionary<string, object>>)result.OutputData["Blobs"]).Single();
        Convert.ToDouble(blob["MeanGray"]).Should().BeApproximately(184.0, 1e-6);
    }

    [Theory]
    [InlineData("CV_16SC3", "Otsu", false)]
    [InlineData("CV_16SC4", "DynamicLocal", false)]
    [InlineData("CV_64FC3", "Otsu", true)]
    [InlineData("CV_64FC4", "DirectBinary", false)]
    public async Task ExecuteAsync_WithHighDepthMultiChannelImages_OnBothPorts_ShouldSucceed(
        string typeName,
        string mode,
        bool enableWatershed)
    {
        var matType = typeName switch
        {
            "CV_16SC3" => MatType.CV_16SC3,
            "CV_16SC4" => MatType.CV_16SC4,
            "CV_64FC3" => MatType.CV_64FC3,
            "CV_64FC4" => MatType.CV_64FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(typeName))
        };

        var op = new Operator($"hd-{typeName}-{mode}", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SegmentationMode", mode, "string"));
        op.AddParameter(TestHelpers.CreateParameter("EnableWatershedSplit", enableWatershed, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 50, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 10000, "int"));
        if (mode == "DynamicLocal")
        {
            op.AddParameter(TestHelpers.CreateParameter("BgKernelSize", 31, "int"));
            op.AddParameter(TestHelpers.CreateParameter("DynamicOffset", 20.0, "double"));
        }

        using var img = new Mat(100, 120, matType, Scalar.All(0));
        using var src = new Mat(100, 120, matType, Scalar.All(10));
        var fgValue = matType.Depth == MatType.CV_64F ? new Scalar(240, 240, 240, 255) : new Scalar(2000, 2000, 2000, 255);
        Cv2.Rectangle(img, new Rect(30, 30, 20, 20), fgValue, -1);
        Cv2.Rectangle(src, new Rect(30, 30, 20, 20), fgValue, -1);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = new ImageWrapper(img.Clone()),
            ["SourceImage"] = new ImageWrapper(src.Clone())
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);
        var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.Channels.Should().Be(3);
        outImg.GetMat().Depth().Should().Be(MatType.CV_8U);
    }

    [Theory]
    [InlineData("Image", "CV_32FC1", float.NaN)]
    [InlineData("Image", "CV_64FC1", double.PositiveInfinity)]
    [InlineData("SourceImage", "CV_32FC3", float.PositiveInfinity)]
    [InlineData("SourceImage", "CV_64FC3", double.NaN)]
    public async Task ExecuteAsync_WithNonFiniteFloatOrDoubleInput_ShouldRejectWithImageNonFiniteInput(
        string targetPort,
        string typeName,
        double badValue)
    {
        var op = new Operator("nonfinite", OperatorType.BlobAnalysis, 0, 0);
        using var valid = new Mat(64, 64, MatType.CV_8UC1, Scalar.Black);
        var badType = typeName switch
        {
            "CV_32FC1" => MatType.CV_32FC1,
            "CV_64FC1" => MatType.CV_64FC1,
            "CV_32FC3" => MatType.CV_32FC3,
            "CV_64FC3" => MatType.CV_64FC3,
            _ => throw new ArgumentOutOfRangeException(nameof(typeName))
        };

        using var bad = new Mat(64, 64, badType, Scalar.All(0));
        if (badType == MatType.CV_32FC1) bad.Set(10, 10, (float)badValue);
        else if (badType == MatType.CV_64FC1) bad.Set(10, 10, badValue);
        else if (badType == MatType.CV_32FC3) bad.Set(10, 10, new Vec3f((float)badValue, 0f, 0f));
        else if (badType == MatType.CV_64FC3) bad.Set(10, 10, new Vec3d(badValue, 0.0, 0.0));

        var inputs = new Dictionary<string, object>();
        if (targetPort == "Image")
        {
            inputs["Image"] = new ImageWrapper(bad.Clone());
        }
        else
        {
            inputs["Image"] = new ImageWrapper(valid.Clone());
            inputs["SourceImage"] = new ImageWrapper(bad.Clone());
        }

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Theory]
    [InlineData("CV_8UC2", "IMAGE_CHANNELS_UNSUPPORTED")]
    [InlineData("CV_8SC1", "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_32SC3", "IMAGE_DEPTH_UNSUPPORTED")]
    public async Task ExecuteAsync_WithUnsupportedDepthOrChannels_ShouldReject(string typeName, string expectedCode)
    {
        var matType = typeName switch
        {
            "CV_8UC2" => MatType.CV_8UC2,
            "CV_8SC1" => MatType.CV_8SC1,
            "CV_32SC3" => MatType.CV_32SC3,
            _ => throw new ArgumentOutOfRangeException(nameof(typeName))
        };

        var op = new Operator("unsupported-layout", OperatorType.BlobAnalysis, 0, 0);
        using var mat = new Mat(32, 32, matType, Scalar.All(0));
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat.Clone())));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(expectedCode);
    }

    [Fact]
    public async Task ExecuteAsync_WithInjectedParameterAndSidecarContextKeys_ShouldSucceed()
    {
        var op = new Operator("sidecar-keys", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 20, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 5000, "int"));

        using var image = CreateTwoAreaBlobImage();
        var inputs = new Dictionary<string, object>
        {
            ["image"] = image,
            ["MinArea"] = 20,
            ["SegmentationMode"] = "Otsu",
            ["__spatial_context__"] = new Dictionary<string, object> { ["FrameId"] = 7 }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_WithWideCanvasBlobBeyond18500_ShouldDetectAndDrawWithoutOverflow()
    {
        var op = new Operator("wide-canvas", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DirectBinary", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 5000, "int"));

        using var mat = new Mat(120, 20000, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mat, new Rect(18600, 40, 30, 30), Scalar.White, -1);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(mat.Clone())));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Convert.ToInt32(result.OutputData!["BlobCount"]).Should().Be(1);
        var blob = ((List<Dictionary<string, object>>)result.OutputData["Blobs"]).Single();
        Convert.ToDouble(blob["CenterX"]).Should().BeGreaterThan(18600.0);
        var outImg = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImg.Width.Should().Be(20000);
        outImg.Height.Should().Be(120);
    }

    private static ImageWrapper CreateTwoAreaBlobImage()
    {
        var image = new Mat(100, 120, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(image, new Rect(10, 10, 10, 10), Scalar.White, -1);
        Cv2.Rectangle(image, new Rect(60, 10, 30, 20), Scalar.White, -1);
        return new ImageWrapper(image);
    }

    [Fact]
    public async Task ExecuteAsync_DirectBinary_WithConstantNon8BitForegroundAndBackgroundMasks_ShouldPreserveBinaryPolarity()
    {
        var op = new Operator("direct-const-16u", OperatorType.BlobAnalysis, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DirectBinary", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Color", "White", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinArea", 100, "int"));
        op.AddParameter(TestHelpers.CreateParameter("MaxArea", 10000, "int"));

        using var white16U = new Mat(64, 64, MatType.CV_16UC1, new Scalar(65535));
        var white16Res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(white16U.Clone())));
        white16Res.IsSuccess.Should().BeTrue(white16Res.ErrorMessage);
        Convert.ToInt32(white16Res.OutputData!["BlobCount"]).Should().Be(1);
        (white16Res.OutputData["Image"] as ImageWrapper)?.Dispose();

        using var white32F = new Mat(64, 64, MatType.CV_32FC1, new Scalar(1.0));
        var white32Res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(white32F.Clone())));
        white32Res.IsSuccess.Should().BeTrue(white32Res.ErrorMessage);
        Convert.ToInt32(white32Res.OutputData!["BlobCount"]).Should().Be(1);
        (white32Res.OutputData["Image"] as ImageWrapper)?.Dispose();

        using var black16U = new Mat(64, 64, MatType.CV_16UC1, new Scalar(0));
        var black16Res = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(new ImageWrapper(black16U.Clone())));
        black16Res.IsSuccess.Should().BeTrue(black16Res.ErrorMessage);
        Convert.ToInt32(black16Res.OutputData!["BlobCount"]).Should().Be(0);
        (black16Res.OutputData["Image"] as ImageWrapper)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_UnitFloatBinaryImage_OnePixelScratch_AndRingConvexity_ShouldBeAccurate()
    {
        // 1. P0: [0, 1] CV_32FC1 image with 0.0f background and 1.0f blob must scale to [0, 255] in DirectBinary mode
        using var unitFloat = new Mat(64, 64, MatType.CV_32FC1, Scalar.All(0.0));
        Cv2.Rectangle(unitFloat, new Rect(16, 16, 24, 24), Scalar.All(1.0), -1);
        var floatOp = new Operator("blob_unit_float", OperatorType.BlobAnalysis, 0, 0);
        floatOp.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DirectBinary", "string"));
        floatOp.AddParameter(TestHelpers.CreateParameter("MinArea", 50, "int"));
        var floatRes = await _operator.ExecuteAsync(floatOp, TestHelpers.CreateImageInputs(new ImageWrapper(unitFloat.Clone())));
        floatRes.IsSuccess.Should().BeTrue(floatRes.ErrorMessage);
        Convert.ToInt32(floatRes.OutputData!["BlobCount"]).Should().Be(1);
        (floatRes.OutputData["Image"] as ImageWrapper)?.Dispose();

        // 2. P1: 1px-wide 60px-long scratch must not be dropped by contour.Length < 3 and must preserve exact 60x1 OBB
        using var scratchMat = new Mat(64, 100, MatType.CV_8UC1, Scalar.Black);
        Cv2.Line(scratchMat, new Point(20, 32), new Point(79, 32), Scalar.White, 1);
        var scratchOp = new Operator("blob_1px_scratch", OperatorType.BlobAnalysis, 0, 0);
        scratchOp.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DirectBinary", "string"));
        scratchOp.AddParameter(TestHelpers.CreateParameter("MinArea", 10, "int"));
        scratchOp.AddParameter(TestHelpers.CreateParameter("MinOrientedRectangularity", 0.85, "double"));
        var scratchRes = await _operator.ExecuteAsync(scratchOp, TestHelpers.CreateImageInputs(new ImageWrapper(scratchMat.Clone())));
        scratchRes.IsSuccess.Should().BeTrue(scratchRes.ErrorMessage);
        Convert.ToInt32(scratchRes.OutputData!["BlobCount"]).Should().Be(1);
        var scratchBlob = ((List<Dictionary<string, object>>)scratchRes.OutputData["Blobs"]).Single();
        Convert.ToDouble(scratchBlob["OrientedRectangularity"]).Should().BeApproximately(1.0, 1e-6);
        (scratchRes.OutputData["Image"] as ImageWrapper)?.Dispose();

        // 2b. Diagonal 1px-wide scratch must keep true elongated aspect ratio & orientation rather than square AABB corners
        using var diagMat = new Mat(80, 80, MatType.CV_8UC1, Scalar.Black);
        Cv2.Line(diagMat, new Point(15, 15), new Point(60, 60), Scalar.White, 1);
        var diagOp = new Operator("blob_1px_diag_scratch", OperatorType.BlobAnalysis, 0, 0);
        diagOp.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DirectBinary", "string"));
        diagOp.AddParameter(TestHelpers.CreateParameter("MinArea", 10, "int"));
        var diagRes = await _operator.ExecuteAsync(diagOp, TestHelpers.CreateImageInputs(new ImageWrapper(diagMat.Clone())));
        diagRes.IsSuccess.Should().BeTrue(diagRes.ErrorMessage);
        var diagBlob = ((List<Dictionary<string, object>>)diagRes.OutputData!["Blobs"]).Single();
        Convert.ToDouble(diagBlob["AspectRatio"]).Should().BeGreaterThan(20.0);
        Math.Abs(Convert.ToDouble(diagBlob["Angle"]) - 45.0).Should().BeLessThan(2.0);
        (diagRes.OutputData["Image"] as ImageWrapper)?.Dispose();

        // 3. P1: Ring with large internal hole must report net convexity < 0.85 (accounting for hole)
        using var ringMat = new Mat(120, 120, MatType.CV_8UC1, Scalar.Black);
        Cv2.Circle(ringMat, new Point(60, 60), 40, Scalar.White, -1);
        Cv2.Circle(ringMat, new Point(60, 60), 22, Scalar.Black, -1);
        var ringOp = new Operator("blob_ring_convexity", OperatorType.BlobAnalysis, 0, 0);
        ringOp.AddParameter(TestHelpers.CreateParameter("SegmentationMode", "DirectBinary", "string"));
        ringOp.AddParameter(TestHelpers.CreateParameter("MinArea", 50, "int"));
        var ringRes = await _operator.ExecuteAsync(ringOp, TestHelpers.CreateImageInputs(new ImageWrapper(ringMat.Clone())));
        ringRes.IsSuccess.Should().BeTrue(ringRes.ErrorMessage);
        var ringBlobs = ringRes.OutputData!["Blobs"].Should().BeOfType<List<Dictionary<string, object>>>().Subject;
        ringBlobs.Should().HaveCount(1);
        Convert.ToDouble(ringBlobs[0]["Convexity"]).Should().BeLessThan(0.80);
        (ringRes.OutputData["Image"] as ImageWrapper)?.Dispose();
    }
}
