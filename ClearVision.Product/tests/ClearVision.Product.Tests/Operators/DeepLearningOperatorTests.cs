// DeepLearningOperatorTests.cs
// 深度学习算子测试

using System.Reflection;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime.Tensors;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

/// <summary>
/// 深度学习算子测试
/// 支持多种 YOLO 版本：YOLOv5, YOLOv6, YOLOv8, YOLOv11
/// </summary>
[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class DeepLearningOperatorTests
{
    private readonly DeepLearningOperator _operator;

    public DeepLearningOperatorTests()
    {
        _operator = new DeepLearningOperator(Substitute.For<ILogger<DeepLearningOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldReturnDeepLearning()
    {
        // Assert
        _operator.OperatorType.Should().Be(OperatorType.DeepLearning);
    }

    #region 参数验证测试

    [Theory]
    [InlineData("model.onnx", 0.5f, "YOLOv8", true)]
    [InlineData("model.onnx", 0.5f, "YOLOv11", true)]
    [InlineData("model.onnx", 0.5f, "YOLOv6", true)]
    [InlineData("model.onnx", 0.5f, "YOLOv5", true)]
    [InlineData("model.onnx", 0.5f, "Auto", true)]
    [InlineData("", 0.5f, "YOLOv8", false)]
    [InlineData("model.onnx", 1.5f, "YOLOv8", false)]
    [InlineData("model.onnx", -0.1f, "YOLOv8", false)]
    public void ValidateParameters_WithVariousInputs_ShouldReturnExpectedResult(
        string modelPath, float confidence, string version, bool expectedValid)
    {
        // Arrange
        var op = CreateTestOperator(modelPath, confidence, version);

        // Act
        var result = _operator.ValidateParameters(op);

        // Assert
        result.IsValid.Should().Be(expectedValid);
    }

    [Fact]
    public void ValidateParameters_WithModelIdAndCatalog_ShouldReturnValid()
    {
        var catalogPath = CreateTempModelCatalog("demo_detection", "detection", "models/demo-detection.onnx");
        try
        {
            var op = CreateTestOperator(string.Empty, 0.5f);
            op.AddParameter(new Parameter(Guid.NewGuid(), "ModelId", "Model Id", string.Empty, "string", "demo_detection"));
            op.AddParameter(new Parameter(Guid.NewGuid(), "ModelCatalogPath", "Model Catalog Path", string.Empty, "file", catalogPath));

            var result = _operator.ValidateParameters(op);

            result.IsValid.Should().BeTrue();
        }
        finally
        {
            File.Delete(catalogPath);
        }
    }

    [Fact]
    public void ParseTargetClasses_WithCustomLabels_ShouldPreferLoadedLabels()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "ParseTargetClasses",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var labels = new[] { "Wire_Brown", "Wire_Black", "Wire_Blue" };
        var result = method!.Invoke(_operator, new object?[] { "Wire_Brown,Wire_Blue", labels });

        result.Should().BeAssignableTo<HashSet<int>>();
        result.As<HashSet<int>>().Should().BeEquivalentTo(new[] { 0, 2 });
    }

    [Fact]
    public void ResolveLabelsPath_ShouldPreferLabelsPathAndFallbackToLegacyLabelFile()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "ResolveLabelsPath",
            BindingFlags.Static | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var withLabelsPath = CreateTestOperator("model.onnx", 0.5f);
        withLabelsPath.AddParameter(new Parameter(Guid.NewGuid(), "LabelsPath", "标签路径", string.Empty, "file", "C:\\labels\\active.txt"));
        withLabelsPath.AddParameter(new Parameter(Guid.NewGuid(), "LabelFile", "旧标签路径", string.Empty, "file", "C:\\labels\\legacy.txt"));

        var preferLabelsPath = method!.Invoke(null, new object?[] { withLabelsPath });
        preferLabelsPath.Should().Be("C:\\labels\\active.txt");

        var legacyOnly = CreateTestOperator("model.onnx", 0.5f);
        legacyOnly.AddParameter(new Parameter(Guid.NewGuid(), "LabelFile", "旧标签路径", string.Empty, "file", "C:\\labels\\legacy.txt"));

        var fallbackLegacy = method.Invoke(null, new object?[] { legacyOnly });
        fallbackLegacy.Should().Be("C:\\labels\\legacy.txt");
    }

    [Fact]
    public void TryResolveBundledLabelsPath_WithoutNamedTargetClasses_ShouldNotReturnBundledLabels()
    {
        var resolverType = typeof(DeepLearningOperator).Assembly.GetType("ClearVision.Product.Infrastructure.Services.DeepLearningLabelResolver");
        resolverType.Should().NotBeNull();

        var method = resolverType!.GetMethod("TryResolveBundledLabelsPath", BindingFlags.Static | BindingFlags.Public, new[] { typeof(string) });
        method.Should().NotBeNull();

        var result = method!.Invoke(null, new object?[] { string.Empty });
        result.Should().BeNull();
    }

    [Fact]
    public void AreLabelsResolvable_WithoutTargetClassesAndWithoutMetadataOrFiles_ShouldReturnFalse()
    {
        var isResolvable = InvokeAreLabelsResolvable(
            explicitLabelPath: string.Empty,
            modelPath: string.Empty,
            targetClassesStr: string.Empty,
            out var resolvedPath);

        isResolvable.Should().BeFalse();
        resolvedPath.Should().BeNull();
    }

    [Fact]
    public void AreLabelsResolvable_WithExplicitLabelsFile_ShouldReturnTrue()
    {
        var labelsPath = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(labelsPath, new[] { "class_a", "class_b" });

            var isResolvable = InvokeAreLabelsResolvable(
                explicitLabelPath: labelsPath,
                modelPath: string.Empty,
                targetClassesStr: string.Empty,
                out var resolvedPath);

            isResolvable.Should().BeTrue();
            resolvedPath.Should().Be(labelsPath);
        }
        finally
        {
            if (File.Exists(labelsPath))
            {
                File.Delete(labelsPath);
            }
        }
    }

    [Fact]
    public void AreLabelsResolvable_WithNamedTargetClassesAndBundledLabels_ShouldReturnTrue()
    {
        var isResolvable = InvokeAreLabelsResolvable(
            explicitLabelPath: string.Empty,
            modelPath: string.Empty,
            targetClassesStr: "Wire_Black,Wire_Blue",
            out var resolvedPath);

        isResolvable.Should().BeTrue();
        resolvedPath.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ParseMetadataNames_ShouldSupportUltralyticsMetadataFormat()
    {
        var labels = InvokeParseMetadataNames("{0: 'Wire_Blue', 1: 'Wire_Black'}");

        labels.Should().Equal("Wire_Blue", "Wire_Black");
    }

    [Fact]
    public void BuildLabelContract_WithMetadataAndExternalLabels_ShouldUseMetadataOnly()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "BuildLabelContract",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var sourceInfo = CreateLabelSourceInfo(
            new[] { "Wire_Blue", "Wire_Black" },
            "ExplicitFile",
            "C:\\labels\\wire.txt",
            isFileBacked: true);

        var result = method!.Invoke(_operator, new object?[] { "model.onnx", new[] { "Wire_Blue", "Wire_Black" }, sourceInfo });

        result.Should().NotBeNull();
        GetPropertyValue<bool>(result!, "IsValid").Should().BeTrue();
        GetPropertyValue<string[]>(result!, "ResolvedLabels").Should().Equal("Wire_Blue", "Wire_Black");
        GetPropertyValue<string>(result!, "ResolvedLabelSource").Should().Be("ModelMetadata");
        GetPropertyValue<string>(result!, "ResolvedLabelPath").Should().BeEmpty();
        GetPropertyValue<string[]>(result!, "ExternalLabels").Should().BeEmpty();
        GetPropertyValue<string>(result!, "ValidationStatus").Should().Be("MetadataOnly");
    }

    [Fact]
    public void BuildLabelContract_WithMismatchedMetadataAndExternalLabels_ShouldStillUseMetadataOnly()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "BuildLabelContract",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var sourceInfo = CreateLabelSourceInfo(
            new[] { "Wire_Black", "Wire_Blue" },
            "ExplicitFile",
            "C:\\labels\\wire.txt",
            isFileBacked: true);

        var result = method!.Invoke(_operator, new object?[] { "model.onnx", new[] { "Wire_Blue", "Wire_Black" }, sourceInfo });

        result.Should().NotBeNull();
        GetPropertyValue<bool>(result!, "IsValid").Should().BeTrue();
        GetPropertyValue<string[]>(result!, "ResolvedLabels").Should().Equal("Wire_Blue", "Wire_Black");
        GetPropertyValue<string>(result!, "ResolvedLabelSource").Should().Be("ModelMetadata");
        GetPropertyValue<string>(result!, "ResolvedLabelPath").Should().BeEmpty();
        GetPropertyValue<string[]>(result!, "ExternalLabels").Should().BeEmpty();
        GetPropertyValue<string>(result!, "ValidationStatus").Should().Be("MetadataOnly");
        GetPropertyValue<string?>(result!, "ValidationMessage").Should().BeNull();
    }

    [Fact]
    public void BuildLabelContract_WithoutMetadataOrExternalLabels_ShouldFailFast()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "BuildLabelContract",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var sourceInfo = CreateLabelSourceInfo(Array.Empty<string>(), "Unavailable", string.Empty, isFileBacked: false);

        var result = method!.Invoke(_operator, new object?[] { "model.onnx", Array.Empty<string>(), sourceInfo });

        result.Should().NotBeNull();
        GetPropertyValue<bool>(result!, "IsValid").Should().BeFalse();
        GetPropertyValue<string>(result!, "ValidationStatus").Should().Be("MissingLabelContract");
        GetPropertyValue<string>(result!, "ValidationMessage").Should().Contain("Label contract missing");
    }

    [Fact]
    public void BuildVisualizationDetections_ShouldApplyVisualOnlyNms_WhenInternalNmsIsDisabled()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "BuildVisualizationDetections",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var nestedType = typeof(DeepLearningOperator).GetNestedType("DetectionResult", BindingFlags.NonPublic);
        nestedType.Should().NotBeNull();
        var listType = typeof(List<>).MakeGenericType(nestedType!);
        var detections = Activator.CreateInstance(listType).Should().BeAssignableTo<System.Collections.IList>().Subject;
        detections.Add(CreateInnerDetectionResult(10f, 10f, 40f, 40f, 0.95f, 0));
        detections.Add(CreateInnerDetectionResult(12f, 12f, 40f, 40f, 0.85f, 0));
        detections.Add(CreateInnerDetectionResult(80f, 80f, 20f, 20f, 0.80f, 0));

        var result = method!.Invoke(_operator, new object?[] { detections, 0.05f, false, 0.45f });

        result.Should().BeAssignableTo<System.Collections.IEnumerable>();
        result.As<System.Collections.IEnumerable>().Cast<object>().Should().HaveCount(2);
    }

    [Fact]
    public void PostprocessYoloV8V11_ShouldUseConfiguredNmsIouThreshold()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PostprocessYoloV8V11",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var tensor = new DenseTensor<float>(new float[1 * 6 * 8], new[] { 1, 6, 8 });
        WriteYoloV8Candidate(tensor, 0, x: 100f, y: 100f, w: 80f, h: 80f, class0: 0.95f, class1: 0.05f);
        WriteYoloV8Candidate(tensor, 1, x: 110f, y: 110f, w: 80f, h: 80f, class0: 0.90f, class1: 0.05f);
        WriteYoloV8Candidate(tensor, 2, x: 240f, y: 240f, w: 40f, h: 40f, class0: 0.10f, class1: 0.92f);

        var strict = method!.Invoke(_operator, new object?[] { tensor, 0.5f, 320, 320, 320, true, 0.45f });
        var permissive = method.Invoke(_operator, new object?[] { tensor, 0.5f, 320, 320, 320, true, 0.95f });

        strict.Should().BeAssignableTo<System.Collections.IEnumerable>();
        permissive.Should().BeAssignableTo<System.Collections.IEnumerable>();
        strict.As<System.Collections.IEnumerable>().Cast<object>().Should().HaveCount(2);
        permissive.As<System.Collections.IEnumerable>().Cast<object>().Should().HaveCount(3);
    }

    [Fact]
    public void PostprocessEndToEndNmsOutput_ShouldParseXyxyScoreClassRows()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PostprocessEndToEndNmsOutput",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var tensor = new DenseTensor<float>(new float[1 * 2 * 6], new[] { 1, 2, 6 });
        tensor[0, 0, 0] = 10f;
        tensor[0, 0, 1] = 20f;
        tensor[0, 0, 2] = 50f;
        tensor[0, 0, 3] = 80f;
        tensor[0, 0, 4] = 0.92f;
        tensor[0, 0, 5] = 1f;
        tensor[0, 1, 0] = 100f;
        tensor[0, 1, 1] = 100f;
        tensor[0, 1, 2] = 120f;
        tensor[0, 1, 3] = 120f;
        tensor[0, 1, 4] = 0.01f;
        tensor[0, 1, 5] = 0f;

        var result = method!.Invoke(_operator, new object?[] { tensor, 0.05f, 640, 640, 640 });

        result.Should().BeAssignableTo<System.Collections.IEnumerable>();
        var detections = result.As<System.Collections.IEnumerable>().Cast<object>().ToList();
        detections.Should().HaveCount(1);
        GetPropertyValue<float>(detections[0], "X").Should().Be(10f);
        GetPropertyValue<float>(detections[0], "Y").Should().Be(20f);
        GetPropertyValue<float>(detections[0], "Width").Should().Be(40f);
        GetPropertyValue<float>(detections[0], "Height").Should().Be(60f);
        GetPropertyValue<float>(detections[0], "Confidence").Should().BeApproximately(0.92f, 0.0001f);
        GetPropertyValue<int>(detections[0], "ClassId").Should().Be(1);
    }

    [Fact]
    public void ShouldUseEndToEndNmsOutput_WhenForcedWithRawYoloAnchorShape_ShouldFailFast()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "ShouldUseEndToEndNmsOutput",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var tensor = new DenseTensor<float>(new float[1 * 6 * 8400], new[] { 1, 6, 8400 });

        var action = () => method!.Invoke(_operator, new object?[] { tensor, DetectionOutputFormat.EndToEndNms, 2 });

        var exception = action.Should().Throw<TargetInvocationException>().Which;
        exception.InnerException.Should().BeOfType<InvalidOperationException>();
        exception.InnerException!.Message.Should().Contain("raw YOLO");
    }

    [Fact]
    public void ShouldUseEndToEndNmsOutput_WhenForcedWithEmptyCompactNmsShape_ShouldAccept()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "ShouldUseEndToEndNmsOutput",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var tensor = new DenseTensor<float>(new float[1 * 100 * 6], new[] { 1, 100, 6 });

        var result = method!.Invoke(_operator, new object?[] { tensor, DetectionOutputFormat.EndToEndNms, 2 });

        result.Should().Be(true);
    }

    [Fact]
    public void ApplyNmsWithStats_WithHeavyOverlap_ShouldKeepTopCandidateAndAvoidQuadraticComparisons()
    {
        var detections = Enumerable.Range(0, 800)
            .Select(i => CreateInnerDetectionResult(
                x: 100f + (i % 3) * 0.2f,
                y: 120f + (i % 3) * 0.2f,
                width: 64f,
                height: 64f,
                confidence: 0.99f - (i * 0.0005f),
                classId: 0))
            .ToList();

        var (kept, comparisons) = InvokeApplyNmsWithStats(detections, 0.45f);

        kept.Should().HaveCount(1);
        comparisons.Should().BeLessThan(2000);
    }

    [Fact]
    public void ApplyNmsWithStats_WithInvalidCandidates_ShouldDiscardInvalidBoxes()
    {
        var detections = new List<object>
        {
            CreateInnerDetectionResult(
                x: 12f,
                y: 12f,
                width: 0f,
                height: 25f,
                confidence: 0.99f,
                classId: 0),
            CreateInnerDetectionResult(
                x: 10f,
                y: 10f,
                width: 20f,
                height: 20f,
                confidence: 0.90f,
                classId: 0)
        };

        var (kept, _) = InvokeApplyNmsWithStats(detections, 0.45f);

        kept.Should().HaveCount(1);
        GetPropertyValue<float>(kept[0], "Width").Should().BeGreaterThan(0f);
        GetPropertyValue<float>(kept[0], "Height").Should().BeGreaterThan(0f);
    }

    [Fact]
    public void ApplyNmsWithStats_WithLargeSeparatedCandidates_ShouldSignificantlyReduceIoUChecks()
    {
        var detections = new List<object>();
        const int rows = 20;
        const int cols = 20;
        const int spacing = 72;
        for (var row = 0; row < rows; row++)
        {
            for (var col = 0; col < cols; col++)
            {
                detections.Add(CreateInnerDetectionResult(
                    x: col * spacing,
                    y: row * spacing,
                    width: 10f,
                    height: 10f,
                    confidence: 0.95f,
                    classId: 0));
            }
        }

        var (kept, comparisons) = InvokeApplyNmsWithStats(detections, 0.45f);
        var naiveComparisons = kept.Count * (kept.Count - 1L) / 2L;

        kept.Should().HaveCount(rows * cols);
        comparisons.Should().BeLessThan(5000);
        comparisons.Should().BeLessThan(naiveComparisons / 10);
    }

    [Theory]
    [InlineData(3, "Object", "Objects: 3")]
    [InlineData(2, "Defect", "Defects: 2")]
    public void BuildStatisticsLabel_ShouldUseAsciiText(int count, string detectionMode, string expected)
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "BuildStatisticsLabel",
            BindingFlags.Static | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var label = method!.Invoke(null, new object?[] { count, detectionMode });
        label.Should().Be(expected);
    }

    [Fact]
    public void GetClassName_WithoutResolvedLabels_ShouldNotFallbackToCoco()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "GetClassName",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var label = method!.Invoke(_operator, new object?[] { 0, Array.Empty<string>() });
        label.Should().Be("class_0");
    }

    [Fact]
    public void PreprocessImage_WithGrayscaleInput_ShouldProduceThreeChannelTensor()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        using var grayscale = new OpenCvSharp.Mat(32, 24, OpenCvSharp.MatType.CV_8UC1, new OpenCvSharp.Scalar(128));

        var tensor = method!.Invoke(_operator, new object?[] { grayscale, 64 });

        tensor.Should().BeAssignableTo<DenseTensor<float>>();
        tensor.As<DenseTensor<float>>().Dimensions.ToArray().Should().Equal(1, 3, 64, 64);
    }

    [Fact]
    public void PreprocessImage_WithFourChannelInput_ShouldProduceThreeChannelTensor()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        using var bgra = new OpenCvSharp.Mat(20, 18, OpenCvSharp.MatType.CV_8UC4, new OpenCvSharp.Scalar(10, 20, 30, 255));

        var tensor = method!.Invoke(_operator, new object?[] { bgra, 64 });

        tensor.Should().BeAssignableTo<DenseTensor<float>>();
        tensor.As<DenseTensor<float>>().Dimensions.ToArray().Should().Equal(1, 3, 64, 64);
    }

    [Fact]
    public void PreprocessImage_WithBgrInput_ShouldPreserveRgbChannelOrderAndScale()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        using var bgr = new OpenCvSharp.Mat(64, 64, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(10, 20, 30));

        var tensor = method!.Invoke(_operator, new object?[] { bgr, 64 }).Should().BeAssignableTo<DenseTensor<float>>().Subject;
        var values = tensor.ToArray();
        var channelSize = 64 * 64;
        values[0].Should().BeApproximately(30f / 255f, 0.0001f);
        values[channelSize].Should().BeApproximately(20f / 255f, 0.0001f);
        values[channelSize * 2].Should().BeApproximately(10f / 255f, 0.0001f);
    }

    [Fact]
    public void PreprocessImage_WithSixteenBitGrayscaleInput_ShouldProduceThreeChannelTensor()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        using var grayscale16 = new OpenCvSharp.Mat(32, 24, OpenCvSharp.MatType.CV_16UC1, new OpenCvSharp.Scalar(4096));

        var tensor = method!.Invoke(_operator, new object?[] { grayscale16, 64 });

        tensor.Should().BeAssignableTo<DenseTensor<float>>();
        tensor.As<DenseTensor<float>>().Dimensions.ToArray().Should().Equal(1, 3, 64, 64);
    }

    [Fact]
    public void PreprocessImage_WithSixteenBitThreeChannelInput_ShouldProduceThreeChannelTensor()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        using var bgr16 = new OpenCvSharp.Mat(20, 18, OpenCvSharp.MatType.CV_16UC3, new OpenCvSharp.Scalar(1024, 2048, 4096));

        var tensor = method!.Invoke(_operator, new object?[] { bgr16, 64 });

        tensor.Should().BeAssignableTo<DenseTensor<float>>();
        tensor.As<DenseTensor<float>>().Dimensions.ToArray().Should().Equal(1, 3, 64, 64);
    }

    [Fact]
    public void PreprocessImage_WithFloatUnitRangeInput_ShouldKeepExpectedScale()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        using var gray32 = new OpenCvSharp.Mat(64, 64, OpenCvSharp.MatType.CV_32FC1, new OpenCvSharp.Scalar(0.5));

        var tensor = method!.Invoke(_operator, new object?[] { gray32, 64 }).Should().BeAssignableTo<DenseTensor<float>>().Subject;
        var values = tensor.ToArray();
        var channelSize = 64 * 64;
        values[0].Should().BeApproximately(0.5f, 0.02f);
        values[channelSize].Should().BeApproximately(0.5f, 0.02f);
        values[channelSize * 2].Should().BeApproximately(0.5f, 0.02f);
    }

    [Fact]
    public void PreprocessImage_WithFloatZeroTo255Input_ShouldUseDirectConversion()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        using var bgr32 = new OpenCvSharp.Mat(64, 64, OpenCvSharp.MatType.CV_32FC3, new OpenCvSharp.Scalar(10, 20, 30));

        var tensor = method!.Invoke(_operator, new object?[] { bgr32, 64 }).Should().BeAssignableTo<DenseTensor<float>>().Subject;
        var values = tensor.ToArray();
        var channelSize = 64 * 64;
        values[0].Should().BeApproximately(30f / 255f, 0.02f);
        values[channelSize].Should().BeApproximately(20f / 255f, 0.02f);
        values[channelSize * 2].Should().BeApproximately(10f / 255f, 0.02f);
    }

    [Fact]
    public void PreprocessImage_WithOutOfRangeFloatInput_ShouldFailClosed()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        using var gray32 = new OpenCvSharp.Mat(64, 64, OpenCvSharp.MatType.CV_32FC1, new OpenCvSharp.Scalar(-10.0));
        gray32.Set(0, 0, 10.0f);

        var action = () => method!.Invoke(_operator, new object?[] { gray32, 64 });

        action.Should().Throw<TargetInvocationException>()
            .WithInnerException<InvalidOperationException>()
            .WithMessage("*[0,1]*[0,255]*[0,65535]*");
    }

    [Fact]
    public async Task ExecuteAsync_WithNamedTargetClassesAndBundledLabels_ShouldContinuePastLabelResolution()
    {
        var op = CreateTestOperator("model.onnx", 0.5f);
        op.AddParameter(new Parameter(Guid.NewGuid(), "TargetClasses", "TargetClasses", string.Empty, "string", "Wire_Black,Wire_Blue"));
        var inputs = CreateTestInputs();

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("模型文件不存在");
        result.ErrorMessage.Should().NotContain("Failed to resolve TargetClasses");
    }

    [Fact]
    public void DetectYoloVersion_WithCustomClassCount_ShouldRecognizeYoloV5Layouts()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "DetectYoloVersion",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var standard = new DenseTensor<float>(new float[1 * 25200 * 7], new[] { 1, 25200, 7 });
        var transposed = new DenseTensor<float>(new float[1 * 7 * 25200], new[] { 1, 7, 25200 });

        method!.Invoke(_operator, new object?[] { standard, 2 }).Should().Be(YoloVersion.YOLOv5);
        method.Invoke(_operator, new object?[] { transposed, 2 }).Should().Be(YoloVersion.YOLOv5);
    }

    [Fact]
    public void SelectDetectionOutputIndex_WithKnownLabelCount_ShouldPreferMatchingRank3Output()
    {
        var outputNames = new[] { "seg_output", "det_output" };
        var outputShapes = new[]
        {
            new[] { 1, 3, 64, 64 },
            new[] { 1, 84, 8400 }
        };

        var (selectedIndex, selectionRule) = InvokeSelectDetectionOutputIndex(outputNames, outputShapes, 80);

        selectedIndex.Should().Be(1);
        selectionRule.Should().Contain("KnownLabelFeature");
    }

    [Fact]
    public void SelectDetectionOutputIndex_WithoutKnownLabelCount_ShouldUseRank3Heuristic()
    {
        var outputNames = new[] { "small_rank3", "large_rank3" };
        var outputShapes = new[]
        {
            new[] { 1, 32, 32 },
            new[] { 1, 84, 8400 }
        };

        var (selectedIndex, selectionRule) = InvokeSelectDetectionOutputIndex(outputNames, outputShapes, 0);

        selectedIndex.Should().Be(1);
        selectionRule.Should().Be("Rank3Heuristic");
    }

    [Fact]
    public void SelectDetectionOutputIndex_WhenNoRank3Output_ShouldFailClosed()
    {
        var outputNames = new[] { "output0", "output1" };
        var outputShapes = new[]
        {
            new[] { 1, 3, 64, 64 },
            new[] { 1, 2, 32, 32 }
        };

        var action = () => InvokeSelectDetectionOutputIndex(outputNames, outputShapes, 0);

        action.Should().Throw<TargetInvocationException>()
            .WithInnerException<InvalidOperationException>()
            .WithMessage("*Could not identify*");
    }

    [Fact]
    public void PostprocessYoloV5V6_ShouldSupportTransposedOutput()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PostprocessYoloV5V6",
            BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var tensor = new DenseTensor<float>(new float[56], new[] { 1, 7, 8 });
        tensor[0, 0, 0] = 100f;
        tensor[0, 1, 0] = 100f;
        tensor[0, 2, 0] = 20f;
        tensor[0, 3, 0] = 20f;
        tensor[0, 4, 0] = 0.9f;
        tensor[0, 5, 0] = 0.1f;
        tensor[0, 6, 0] = 0.95f;

        var result = method!.Invoke(_operator, new object?[] { tensor, 0.5f, 200, 200, 200, false, 0.45f });

        result.Should().BeAssignableTo<System.Collections.IEnumerable>();
        var detections = result.As<System.Collections.IEnumerable>().Cast<object>().ToList();
        detections.Should().HaveCount(1);
        detections[0].GetType().GetProperty("ClassId")!.GetValue(detections[0]).Should().Be(1);
    }

    #endregion

    #region YOLO 版本支持测试

    [Theory]
    [InlineData("YOLOv5")]
    [InlineData("YOLOv6")]
    [InlineData("YOLOv8")]
    [InlineData("YOLOv11")]
    [InlineData("Auto")]
    [InlineData("v5")]
    [InlineData("v6")]
    [InlineData("v8")]
    [InlineData("v11")]
    [InlineData("5")]
    [InlineData("6")]
    [InlineData("8")]
    [InlineData("11")]
    public void ExecuteAsync_WithDifferentYoloVersions_ShouldAcceptAllFormats(string version)
    {
        // Arrange
        var op = CreateTestOperator("non_existent.onnx", 0.5f, version);
        var inputs = CreateTestInputs();

        // Act
        // 这里不会真的执行模型，因为模型不存在
        // 我们只是想验证参数解析不会报错
        var exception = Record.Exception(() => _operator.ValidateParameters(op));

        // Assert
        exception.Should().BeNull();
    }

    #endregion

    #region 错误处理测试

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        // Act
        var op = CreateTestOperator("model.onnx", 0.5f);
        var result = await _operator.ExecuteAsync(op, null);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("未提供输入图像");
    }

    [Fact]
    public async Task ExecuteAsync_WithoutImage_ShouldReturnFailure()
    {
        // Arrange
        var op = CreateTestOperator("model.onnx", 0.5f);
        var inputs = new Dictionary<string, object>();

        // Act
        var result = await _operator.ExecuteAsync(op, inputs);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("未提供输入图像");
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyModelPath_ShouldReturnFailure()
    {
        // Arrange
        var op = CreateTestOperator(string.Empty, 0.5f);
        var inputs = CreateTestInputs();

        // Act
        var result = await _operator.ExecuteAsync(op, inputs);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("未指定模型路径");
    }

    [Fact]
    public async Task ExecuteAsync_WithNonExistentModel_ShouldReturnFailure()
    {
        // Arrange
        var op = CreateTestOperator("non_existent_model.onnx", 0.5f);
        var inputs = CreateTestInputs();

        // Act
        var result = await _operator.ExecuteAsync(op, inputs);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("模型文件不存在");
    }

    [Fact]
    public void PreprocessImage_WithSigned16BitMultiChannelInputs_ShouldNotCrash()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);
        method.Should().NotBeNull();

        foreach (var matType in new[] { OpenCvSharp.MatType.CV_16SC1, OpenCvSharp.MatType.CV_16SC3, OpenCvSharp.MatType.CV_16SC4 })
        {
            using var mat = new OpenCvSharp.Mat(16, 16, matType, new OpenCvSharp.Scalar(-1000, 0, 1000, 2000));
            if (mat.Channels() == 1) mat.Set(0, 0, (short)1000); else if (mat.Channels() == 3) mat.Set(0, 0, new OpenCvSharp.Vec3s(1000, 500, -500)); else mat.Set(0, 0, new OpenCvSharp.Vec4s(1000, 500, -500, 1000));
            var tensor = method!.Invoke(_operator, new object?[] { mat, 64 });
            tensor.Should().BeAssignableTo<DenseTensor<float>>();
            tensor.As<DenseTensor<float>>().Dimensions.ToArray().Should().Equal(1, 3, 64, 64);
        }
    }

    [Fact]
    public void PreprocessImage_WithDoubleMultiChannelInputs_ShouldNotCrash()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);
        method.Should().NotBeNull();

        foreach (var matType in new[] { OpenCvSharp.MatType.CV_64FC1, OpenCvSharp.MatType.CV_64FC3, OpenCvSharp.MatType.CV_64FC4 })
        {
            using var mat = new OpenCvSharp.Mat(16, 16, matType, new OpenCvSharp.Scalar(0.25, 0.5, 0.75, 1.0));
            var tensor = method!.Invoke(_operator, new object?[] { mat, 64 });
            tensor.Should().BeAssignableTo<DenseTensor<float>>();
            tensor.As<DenseTensor<float>>().Dimensions.ToArray().Should().Equal(1, 3, 64, 64);
        }
    }

    [Fact]
    public void PreprocessImage_WithSixteenBitFourChannelInput_ShouldProduceThreeChannelTensor()
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "PreprocessImage",
            BindingFlags.Instance | BindingFlags.NonPublic);
        method.Should().NotBeNull();

        using var bgra16 = new OpenCvSharp.Mat(16, 16, OpenCvSharp.MatType.CV_16UC4, new OpenCvSharp.Scalar(1024, 2048, 4096, 65535));
        var tensor = method!.Invoke(_operator, new object?[] { bgra16, 64 });
        tensor.Should().BeAssignableTo<DenseTensor<float>>();
        tensor.As<DenseTensor<float>>().Dimensions.ToArray().Should().Equal(1, 3, 64, 64);
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloatInput_ShouldFailWithContractError()
    {
        var op = CreateTestOperator("model.onnx", 0.5f);
        using var mat = new OpenCvSharp.Mat(16, 16, OpenCvSharp.MatType.CV_32FC3, new OpenCvSharp.Scalar(0.5, 0.5, 0.5));
        mat.Set(0, 0, new OpenCvSharp.Vec3f(float.NaN, 0.5f, 0.5f));
        using var wrapper = new ImageWrapper(mat.Clone());
        wrapper.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedDepthAndChannels_ShouldFailWithContractError()
    {
        var op = CreateTestOperator("model.onnx", 0.5f);

        using (var int32Mat = new OpenCvSharp.Mat(16, 16, OpenCvSharp.MatType.CV_32SC1, new OpenCvSharp.Scalar(1)))
        using (var int32Wrapper = new ImageWrapper(int32Mat.Clone()))
        {
            int32Wrapper.AddRef();
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = int32Wrapper });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }

        using (var twoChMat = new OpenCvSharp.Mat(16, 16, OpenCvSharp.MatType.CV_8UC2, new OpenCvSharp.Scalar(1, 2)))
        using (var twoChWrapper = new ImageWrapper(twoChMat.Clone()))
        {
            twoChWrapper.AddRef();
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = twoChWrapper });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseInsensitiveImagePorts_ShouldFail()
    {
        var op = CreateTestOperator("model.onnx", 0.5f);
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = CreateTestImage(),
            ["image"] = CreateTestImage()
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Image");
    }

    #endregion

    #region Helper Methods

    private static Operator CreateTestOperator(string modelPath, float confidence, string? version = null)
    {
        var op = new Operator("深度学习测试", OperatorType.DeepLearning, 0, 0);

        if (!string.IsNullOrEmpty(modelPath))
        {
            op.AddParameter(new Parameter(
                Guid.NewGuid(),
                "ModelPath",
                "模型路径",
                "ONNX模型文件路径",
                "file",
                modelPath,
                null,
                null,
                true,
                null
            ));
        }

        op.AddParameter(new Parameter(
            Guid.NewGuid(),
            "Confidence",
            "置信度阈值",
            "检测置信度阈值",
            "double",
            confidence,
            0.0,
            1.0,
            true,
            null
        ));

        // 添加版本参数
        op.AddParameter(new Parameter(
            Guid.NewGuid(),
            "ModelVersion",
            "YOLO版本",
            "YOLO模型版本",
            "enum",
            version ?? "Auto",
            null,
            null,
            true,
            null
        ));

        // 添加输入尺寸参数
        op.AddParameter(new Parameter(
            Guid.NewGuid(),
            "InputSize",
            "输入尺寸",
            "模型输入尺寸",
            "int",
            640,
            320,
            1280,
            true,
            null
        ));

        return op;
    }

    private static Dictionary<string, object> CreateTestInputs()
    {
        var imageData = CreateTestImage();

        return new Dictionary<string, object>
        {
            { "Image", imageData }
        };
    }

    private static string CreateTempModelCatalog(string modelId, string type, string artifactPath)
    {
        var catalogPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        var json =
            $$"""
            {
              "models": [
                {
                  "id": "{{modelId}}",
                  "name": "Demo Detection",
                  "type": "{{type}}",
                  "path": "{{artifactPath}}",
                  "version": "1.0.0",
                  "execution_provider": "cpu"
                }
              ]
            }
            """;

        File.WriteAllText(catalogPath, json);
        return catalogPath;
    }

    private static byte[] CreateTestImage()
    {
        // 创建一个简单的 100x100 红色 PNG 图像
        using var mat = new OpenCvSharp.Mat(100, 100, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(0, 0, 255));
        return mat.ToBytes(".png");
    }

    private static object CreateInnerDetectionResult(float x, float y, float width, float height, float confidence, int classId)
    {
        var type = typeof(DeepLearningOperator).GetNestedType("DetectionResult", BindingFlags.NonPublic);
        type.Should().NotBeNull();

        var instance = Activator.CreateInstance(type!);
        type!.GetProperty("X")!.SetValue(instance, x);
        type.GetProperty("Y")!.SetValue(instance, y);
        type.GetProperty("Width")!.SetValue(instance, width);
        type.GetProperty("Height")!.SetValue(instance, height);
        type.GetProperty("Confidence")!.SetValue(instance, confidence);
        type.GetProperty("ClassId")!.SetValue(instance, classId);
        return instance!;
    }

    private static void WriteYoloV8Candidate(
        DenseTensor<float> tensor,
        int anchor,
        float x,
        float y,
        float w,
        float h,
        float class0,
        float class1)
    {
        tensor[0, 0, anchor] = x;
        tensor[0, 1, anchor] = y;
        tensor[0, 2, anchor] = w;
        tensor[0, 3, anchor] = h;
        tensor[0, 4, anchor] = class0;
        tensor[0, 5, anchor] = class1;
    }

    private static object CreateLabelSourceInfo(string[] labels, string source, string path, bool isFileBacked)
    {
        var type = typeof(DeepLearningOperator).GetNestedType("LabelSourceInfo", BindingFlags.NonPublic);
        type.Should().NotBeNull();

        var instance = Activator.CreateInstance(type!);
        type!.GetProperty("Labels")!.SetValue(instance, labels);
        type.GetProperty("Source")!.SetValue(instance, source);
        type.GetProperty("Path")!.SetValue(instance, path);
        type.GetProperty("IsFileBacked")!.SetValue(instance, isFileBacked);
        return instance!;
    }

    private static T GetPropertyValue<T>(object instance, string propertyName)
    {
        var property = instance.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        property.Should().NotBeNull();
        return (T)property!.GetValue(instance)!;
    }

    private static bool InvokeAreLabelsResolvable(
        string? explicitLabelPath,
        string? modelPath,
        string targetClassesStr,
        out string? resolvedPath)
    {
        var resolverType = typeof(DeepLearningOperator).Assembly.GetType("ClearVision.Product.Infrastructure.Services.DeepLearningLabelResolver");
        resolverType.Should().NotBeNull();

        var method = resolverType!.GetMethod(
            "AreLabelsResolvable",
            BindingFlags.Static | BindingFlags.Public);
        method.Should().NotBeNull();

        var args = new object?[] { explicitLabelPath, modelPath, targetClassesStr, null };
        var isResolvable = method!.Invoke(null, args).Should().BeOfType<bool>().Subject;
        resolvedPath = args[3]?.ToString();
        return isResolvable;
    }

    private static (int SelectedIndex, string SelectionRule) InvokeSelectDetectionOutputIndex(
        IReadOnlyList<string> outputNames,
        IReadOnlyList<int[]> outputShapes,
        int knownLabelCount)
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "SelectDetectionOutputIndex",
            BindingFlags.Static | BindingFlags.NonPublic);

        method.Should().NotBeNull();

        var tuple = method!.Invoke(null, new object?[] { outputNames, outputShapes, knownLabelCount });
        tuple.Should().NotBeNull();
        var tupleType = tuple!.GetType();
        var selectedIndex = (int)(tupleType.GetField("Item1")!.GetValue(tuple)!);
        var selectionRule = (string)(tupleType.GetField("Item2")!.GetValue(tuple)!);
        return (selectedIndex, selectionRule);
    }

    private (List<object> Kept, long Comparisons) InvokeApplyNmsWithStats(
        IReadOnlyList<object> detections,
        float iouThreshold)
    {
        var method = typeof(DeepLearningOperator).GetMethod(
            "ApplyNmsWithStats",
            BindingFlags.Instance | BindingFlags.NonPublic);
        method.Should().NotBeNull();

        var nestedType = typeof(DeepLearningOperator).GetNestedType("DetectionResult", BindingFlags.NonPublic);
        nestedType.Should().NotBeNull();

        var listType = typeof(List<>).MakeGenericType(nestedType!);
        var typedDetections = Activator.CreateInstance(listType).Should().BeAssignableTo<System.Collections.IList>().Subject;
        foreach (var detection in detections)
        {
            typedDetections.Add(detection);
        }

        var tuple = method!.Invoke(_operator, new object?[] { typedDetections, iouThreshold });
        tuple.Should().NotBeNull();

        var tupleType = tuple!.GetType();
        var kept = ((System.Collections.IEnumerable)tupleType.GetField("Item1")!.GetValue(tuple)!)
            .Cast<object>()
            .ToList();
        var comparisons = (long)tupleType.GetField("Item2")!.GetValue(tuple)!;
        return (kept, comparisons);
    }

    private static string[] InvokeParseMetadataNames(string rawNames)
    {
        var resolverType = typeof(DeepLearningOperator).Assembly.GetType("ClearVision.Product.Infrastructure.Services.DeepLearningLabelResolver");
        resolverType.Should().NotBeNull();

        var method = resolverType!.GetMethod("ParseMetadataNames", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        method.Should().NotBeNull();

        return method!.Invoke(null, new object?[] { rawNames }).Should().BeAssignableTo<string[]>().Subject;
    }

    [Fact]
    public void TryBuildSegmentationOperator_WithInvalidSegmentationParams_ShouldFailClosed()
    {
        var opInvalidMasks = CreateTestOperator("model.onnx", 0.5f);
        opInvalidMasks.AddParameter(new Parameter(Guid.NewGuid(), "MaxClassMasks", "MaxClassMasks", string.Empty, "string", "abc"));

        var okMasks = _operator.TryBuildSegmentationOperator(opInvalidMasks, null!, null!, out var builtMasks, out var masksError);
        okMasks.Should().BeFalse();
        builtMasks.Should().BeNull();
        masksError.Should().Contain("MaxClassMasks");

        var opInvalidScale = CreateTestOperator("model.onnx", 0.5f);
        opInvalidScale.AddParameter(new Parameter(Guid.NewGuid(), "ScaleToUnitRange", "ScaleToUnitRange", string.Empty, "string", "maybe"));

        var okScale = _operator.TryBuildSegmentationOperator(opInvalidScale, null!, null!, out var builtScale, out var scaleError);
        okScale.Should().BeFalse();
        builtScale.Should().BeNull();
        scaleError.Should().Contain("ScaleToUnitRange");
    }

    [Fact]
    public void SelectDetectionOutputIndexForFormat_WithCoco80EndToEndOutputs_ShouldSelectCompactNmsTensor()
    {
        var names = new[] { "aux_mask", "detections" };
        var shapes3D = new[] { new[] { 1, 32, 160, 160 }, new[] { 1, 300, 6 } };

        var explicit3D = DeepLearningOperator.SelectDetectionOutputIndexForFormat(
            names,
            shapes3D,
            knownLabelCount: 80,
            DetectionOutputFormat.EndToEndNms);
        explicit3D.SelectedIndex.Should().Be(1);
        explicit3D.SelectionRule.Should().Be("EndToEndNmsExplicit");

        var auto3D = DeepLearningOperator.SelectDetectionOutputIndex(names, shapes3D, knownLabelCount: 80);
        auto3D.SelectedIndex.Should().Be(1);

        var shapes2D = new[] { new[] { 1, 32, 160, 160 }, new[] { 100, 6 } };
        var explicit2D = DeepLearningOperator.SelectDetectionOutputIndexForFormat(
            names,
            shapes2D,
            knownLabelCount: 80,
            DetectionOutputFormat.EndToEndNms);
        explicit2D.SelectedIndex.Should().Be(1);
        explicit2D.SelectionRule.Should().Be("EndToEndNmsExplicit");

        // Auto 模式下，2 类 raw YOLOv8 [1,6,8400] 配错误 80 类标签文件不得被 EndToEndNmsFallback 放行，必须 fail-closed
        var rawTwoClassYolo = new[] { new[] { 1, 6, 8400 } };
        var act = () => DeepLearningOperator.SelectDetectionOutputIndex(
            new[] { "output0" },
            rawTwoClassYolo,
            knownLabelCount: 80);
        act.Should().Throw<InvalidOperationException>().WithMessage("*80*");
    }

    [Fact]
    public void ComputeLetterboxGeometry_WithExtremeAspectRatio_ShouldClampPositiveDimensionsAndInvertCleanly()
    {
        var extreme = DeepLearningOperator.ComputeLetterboxGeometry(2000, 2, 640);
        extreme.NewWidth.Should().Be(640);
        extreme.NewHeight.Should().BeGreaterThanOrEqualTo(1);
        extreme.ScaleX.Should().BeGreaterThan(0f);
        extreme.ScaleY.Should().BeGreaterThan(0f);

        var rect = DeepLearningOperator.ComputeLetterboxGeometry(1920, 1080, 640);
        rect.NewWidth.Should().Be(640);
        rect.NewHeight.Should().Be(360);
        rect.XOffset.Should().Be(0);
        rect.YOffset.Should().Be(140);

        var method = typeof(DeepLearningOperator).GetMethod(
            "PostprocessEndToEndNmsOutput",
            BindingFlags.Instance | BindingFlags.NonPublic);
        method.Should().NotBeNull();

        // 在 640x640 letterbox 空间内对应整张原图的框 [XOffset, YOffset, XOffset+NewWidth, YOffset+NewHeight]
        var tensor = new DenseTensor<float>(new float[1 * 1 * 6], new[] { 1, 1, 6 });
        tensor[0, 0, 0] = rect.XOffset;
        tensor[0, 0, 1] = rect.YOffset;
        tensor[0, 0, 2] = rect.XOffset + rect.NewWidth;
        tensor[0, 0, 3] = rect.YOffset + rect.NewHeight;
        tensor[0, 0, 4] = 0.95f;
        tensor[0, 0, 5] = 0f;

        var detections = method!.Invoke(_operator, new object?[] { tensor, 0.5f, 1920, 1080, 640 })
            .As<System.Collections.IEnumerable>()
            .Cast<object>()
            .ToList();
        detections.Should().HaveCount(1);
        GetPropertyValue<float>(detections[0], "X").Should().BeApproximately(0f, 1e-3f);
        GetPropertyValue<float>(detections[0], "Y").Should().BeApproximately(0f, 1e-3f);
        GetPropertyValue<float>(detections[0], "Width").Should().BeApproximately(1920f, 1e-2f);
        GetPropertyValue<float>(detections[0], "Height").Should().BeApproximately(1080f, 1e-2f);
    }

    [Fact]
    public void PostprocessDetections_WithNaNAndDegenerateBoxes_ShouldFilterInvalidCandidates()
    {
        var e2eMethod = typeof(DeepLearningOperator).GetMethod(
            "PostprocessEndToEndNmsOutput",
            BindingFlags.Instance | BindingFlags.NonPublic);
        e2eMethod.Should().NotBeNull();

        var e2eTensor = new DenseTensor<float>(new float[1 * 3 * 6], new[] { 1, 3, 6 });
        // row 0: NaN confidence
        e2eTensor[0, 0, 0] = 10f; e2eTensor[0, 0, 1] = 10f; e2eTensor[0, 0, 2] = 50f; e2eTensor[0, 0, 3] = 50f; e2eTensor[0, 0, 4] = float.NaN; e2eTensor[0, 0, 5] = 0f;
        // row 1: zero-width box
        e2eTensor[0, 1, 0] = 20f; e2eTensor[0, 1, 1] = 20f; e2eTensor[0, 1, 2] = 20f; e2eTensor[0, 1, 3] = 60f; e2eTensor[0, 1, 4] = 0.9f; e2eTensor[0, 1, 5] = 0f;
        // row 2: valid box
        e2eTensor[0, 2, 0] = 10f; e2eTensor[0, 2, 1] = 20f; e2eTensor[0, 2, 2] = 50f; e2eTensor[0, 2, 3] = 80f; e2eTensor[0, 2, 4] = 0.85f; e2eTensor[0, 2, 5] = 1f;

        var e2eKept = e2eMethod!.Invoke(_operator, new object?[] { e2eTensor, 0.5f, 640, 640, 640 })
            .As<System.Collections.IEnumerable>().Cast<object>().ToList();
        e2eKept.Should().HaveCount(1);
        GetPropertyValue<int>(e2eKept[0], "ClassId").Should().Be(1);

        var v8Method = typeof(DeepLearningOperator).GetMethod(
            "PostprocessYoloV8V11",
            BindingFlags.Instance | BindingFlags.NonPublic);
        v8Method.Should().NotBeNull();

        var v8Tensor = new DenseTensor<float>(new float[1 * 6 * 8], new[] { 1, 6, 8 });
        WriteYoloV8Candidate(v8Tensor, 0, x: float.NaN, y: 100f, w: 40f, h: 40f, class0: 0.95f, class1: 0.05f);
        WriteYoloV8Candidate(v8Tensor, 1, x: 100f, y: 100f, w: 0f, h: 40f, class0: 0.95f, class1: 0.05f);
        WriteYoloV8Candidate(v8Tensor, 2, x: 160f, y: 160f, w: 40f, h: 40f, class0: 0.1f, class1: 0.9f);

        var v8Kept = v8Method!.Invoke(_operator, new object?[] { v8Tensor, 0.5f, 320, 320, 320, true, 0.45f })
            .As<System.Collections.IEnumerable>().Cast<object>().ToList();
        v8Kept.Should().HaveCount(1);
        GetPropertyValue<int>(v8Kept[0], "ClassId").Should().Be(1);
    }

    #endregion
}
