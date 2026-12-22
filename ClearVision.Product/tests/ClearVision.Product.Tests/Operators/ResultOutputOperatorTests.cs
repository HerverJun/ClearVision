// ResultOutputOperatorTests.cs
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class ResultOutputOperatorTests
{
    private readonly ResultOutputOperator _operator;

    public ResultOutputOperatorTests()
    {
        _operator = new ResultOutputOperator(Substitute.For<ILogger<ResultOutputOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeResultOutput()
    {
        _operator.OperatorType.Should().Be(OperatorType.ResultOutput);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnSuccess()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithImageWrapper_ShouldKeepOutputImageUsable()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        var image = TestHelpers.CreateTestImage();

        try
        {
            var inputs = TestHelpers.CreateImageInputs(image);
            var result = await _operator.ExecuteAsync(op, inputs);

            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().NotBeNull();
            result.OutputData.Should().ContainKey("Image");

            var outputImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var outputBytes = outputImage.GetBytes();
            outputBytes.Length.Should().BeGreaterThan(0);
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithImageWrapperOnResultPort_ShouldKeepOutputUsable()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        var image = TestHelpers.CreateTestImage();

        try
        {
            var inputs = new Dictionary<string, object>
            {
                { "Result", image }
            };

            var result = await _operator.ExecuteAsync(op, inputs);

            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().NotBeNull();
            result.OutputData.Should().ContainKey("Result");

            var outputImage = result.OutputData!["Result"].Should().BeOfType<ImageWrapper>().Subject;
            var outputBytes = outputImage.GetBytes();
            outputBytes.Length.Should().BeGreaterThan(0);
        }
        finally
        {
            if (image.RefCount > 0)
            {
                image.Release();
            }
        }
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithTextInput_ShouldPassThroughText()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        var inputs = new Dictionary<string, object>
        {
            { "Text", "OCR result text" },
            { "IsSuccess", true }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotBeNull();
        result.OutputData.Should().ContainKey("Text");
        result.OutputData!["Text"].Should().Be("OCR result text");
        result.OutputData.Should().ContainKey("IsSuccess");
        result.OutputData["IsSuccess"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_WithAllBusinessPorts_ShouldPassThroughWithoutOverwriting()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        var image = new object();
        var data = new Dictionary<string, object> { ["area"] = 12.5, ["unit"] = "mm2" };
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = image,
            ["Result"] = "OK",
            ["Text"] = "CODE-42",
            ["Data"] = data
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image").WhoseValue.Should().BeSameAs(image);
        result.OutputData.Should().ContainKey("Result").WhoseValue.Should().Be("OK");
        result.OutputData.Should().ContainKey("Text").WhoseValue.Should().Be("CODE-42");
        result.OutputData.Should().ContainKey("Data").WhoseValue.Should().BeSameAs(data);
    }

    [Fact]
    public async Task ExecuteAsync_ByDefault_ShouldNotWriteTempFile()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Text"] = "OCR result text"
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().NotContainKey("FilePath");
    }

    [Fact]
    public async Task ExecuteAsync_SaveToFile_ShouldUseGovernedQuotaBoundedStorage()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cv-result-output-{Guid.NewGuid():N}");
        var now = DateTimeOffset.Parse("2026-08-31T00:00:00Z");
        try
        {
            var storage = new ResultOutputStorage(
                root,
                maxFiles: 2,
                maxBytes: 1024,
                retention: TimeSpan.FromDays(1),
                utcNow: () => now);
            var sut = new ResultOutputOperator(Substitute.For<ILogger<ResultOutputOperator>>(), storage);
            var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("SaveToFile", true, "bool"));

            for (var index = 0; index < 3; index++)
            {
                now = now.AddSeconds(1);
                var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Text"] = $"output-{index}" });
                result.IsSuccess.Should().BeTrue();
                result.OutputData!["FilePath"].Should().BeOfType<string>().Subject.Should().StartWith(Path.GetFullPath(root));
            }

            var health = sut.GetOutputStorageHealth();
            health.FileCount.Should().Be(2);
            health.TotalBytes.Should().BeLessThanOrEqualTo(1024);
            health.TrimmedFileCount.Should().BeGreaterThan(0);
            health.GapDetected.Should().BeTrue();

            now = now.AddDays(2);
            sut.GetOutputStorageHealth().FileCount.Should().Be(0);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithDetectionDiagnostics_ShouldNormalizeDetectionListForJsonOutput()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", "JSON", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SaveToFile", false, "bool"));

        var inputs = new Dictionary<string, object>
        {
            ["Result"] = new Dictionary<string, object>
            {
                ["ActualOrder"] = new[] { "Wire_Brown", "Wire_Black" },
                ["SortedDetections"] = new DetectionList(new[]
                {
                    new DetectionResult("Wire_Brown", 0.95f, 10, 20, 30, 40)
                })
            }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Output");

        using var document = JsonDocument.Parse(result.OutputData!["Output"].Should().BeOfType<string>().Subject);
        document.RootElement.GetProperty("Result").GetProperty("ActualOrder")[0].GetString().Should().Be("Wire_Brown");
        var sortedDetection = document.RootElement.GetProperty("Result").GetProperty("SortedDetections")[0];
        sortedDetection.GetProperty("Label").GetString().Should().Be("Wire_Brown");
        sortedDetection.GetProperty("CenterX").GetSingle().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithLargeDetectionList_ShouldCapFormattedOutputOnly()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", "JSON", "string"));
        op.AddParameter(TestHelpers.CreateParameter("MaxFormattedCollectionItems", 3, "int"));

        var detectionList = new DetectionList(Enumerable.Range(0, 10)
            .Select(index => new DetectionResult($"Wire_{index}", 0.9f, index, index + 1, 10, 12)));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Result"] = detectionList
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Result"].Should().BeSameAs(detectionList);

        using var document = JsonDocument.Parse(result.OutputData["Output"].Should().BeOfType<string>().Subject);
        var formattedResult = document.RootElement.GetProperty("Result");
        formattedResult.GetProperty("Truncated").GetBoolean().Should().BeTrue();
        formattedResult.GetProperty("TotalCount").GetInt32().Should().Be(10);
        formattedResult.GetProperty("OmittedCount").GetInt32().Should().Be(7);
        formattedResult.GetProperty("Items").GetArrayLength().Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullValues_ShouldPreserveNullInJsonOutput()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", "JSON", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Result"] = null!,
            ["Data"] = new Dictionary<string, object>
            {
                ["NullableValue"] = null!
            }
        });

        result.IsSuccess.Should().BeTrue();
        using var document = JsonDocument.Parse(result.OutputData!["Output"].Should().BeOfType<string>().Subject);
        document.RootElement.GetProperty("Result").ValueKind.Should().Be(JsonValueKind.Null);
        document.RootElement.GetProperty("Data").GetProperty("NullableValue").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task ExecuteAsync_WithStructuredResult_ShouldSerializeAsJsonInCsvNotDotNetTypeName()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", "CSV", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Result"] = new Dictionary<string, object>
            {
                ["measureValue"] = 12.5,
                ["ok"] = true
            }
        });

        result.IsSuccess.Should().BeTrue();
        var output = result.OutputData!["Output"].Should().BeOfType<string>().Subject;
        // 结构化字典应序列化为 JSON，而不是 .NET 类型名。
        output.Should().NotContain("System.Collections");
        output.Should().Contain("measureValue");
        output.Should().Contain("12.5");
    }

    [Fact]
    public async Task ExecuteAsync_WithStructuredData_ShouldSerializeAsJsonInTextNotDotNetTypeName()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", "Text", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Data"] = new List<object> { "A", "B", "C" }
        });

        result.IsSuccess.Should().BeTrue();
        var output = result.OutputData!["Output"].Should().BeOfType<string>().Subject;
        output.Should().NotContain("System.Collections");
        output.Should().Contain("\"A\"");
    }

    [Theory]
    [InlineData("CSV", "Result,")]
    [InlineData("Text", "Result: ")]
    public async Task ExecuteAsync_WithNullValues_ShouldKeepCsvAndTextOutputUsable(string format, string expectedFragment)
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", format, "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Result"] = null!,
            ["Data"] = "ok"
        });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Output"].Should().BeOfType<string>().Subject.Should().Contain(expectedFragment);
    }

    [Fact]
    public async Task ExecuteAsync_SaveToFile_WhenStorageThrows_ShouldSoftDegradeWithSaveError()
    {
        var storage = Substitute.For<IResultOutputStorage>();
        storage.Save(Arg.Any<string>(), Arg.Any<string>()).Returns(_ => throw new IOException("disk full"));
        var sut = new ResultOutputOperator(Substitute.For<ILogger<ResultOutputOperator>>(), storage);
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", "Text", "string"));
        op.AddParameter(TestHelpers.CreateParameter("SaveToFile", true, "bool"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Text"] = "payload" });

        result.IsSuccess.Should().BeTrue();
        result.OutputData!["Output"].Should().Be("payload");
        result.OutputData["FilePath"].Should().Be(string.Empty);
        result.OutputData.Should().ContainKey("SaveError").WhoseValue.Should().BeOfType<string>().Subject.Should().Contain("disk full");
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseInsensitiveDeclaredPort_ShouldFail()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        var inputs = new Dictionary<string, object>
        {
            ["Result"] = "OK",
            ["result"] = "NG"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Result");
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidFormat_ShouldFail()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Format", "XML", "string"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Result"] = "OK" });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Format");
    }

    [Fact]
    public async Task ExecuteAsync_WithImageOnly_ShouldAddRefForBothImageAndOutputFallback()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        var image = TestHelpers.CreateTestImage();
        var initialRefCount = image.RefCount;

        try
        {
            var inputs = new Dictionary<string, object> { ["Image"] = image };
            var result = await _operator.ExecuteAsync(op, inputs);

            result.IsSuccess.Should().BeTrue();
            result.OutputData!["Image"].Should().BeSameAs(image);
            result.OutputData["Output"].Should().BeSameAs(image);
            image.RefCount.Should().Be(initialRefCount);
        }
        finally
        {
            while (image.RefCount > 0)
            {
                image.Release();
            }
        }
    }

    [Theory]
    [InlineData("CV_16UC1")]
    [InlineData("CV_16SC1")]
    [InlineData("CV_32FC1")]
    [InlineData("CV_64FC1")]
    [InlineData("CV_8UC4")]
    public async Task ExecuteAsync_WithAdmittedImageDepths_ShouldPassThrough(string matTypeName)
    {
        var matType = matTypeName switch
        {
            "CV_16UC1" => MatType.CV_16UC1,
            "CV_16SC1" => MatType.CV_16SC1,
            "CV_32FC1" => MatType.CV_32FC1,
            "CV_64FC1" => MatType.CV_64FC1,
            "CV_8UC4" => MatType.CV_8UC4,
            _ => throw new ArgumentOutOfRangeException(nameof(matTypeName))
        };
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        using var mat = new Mat(8, 8, matType, Scalar.All(1));
        var wrapper = new ImageWrapper(mat.Clone());

        try
        {
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });
            result.IsSuccess.Should().BeTrue();
            result.OutputData!["Image"].Should().BeSameAs(wrapper);
        }
        finally
        {
            while (wrapper.RefCount > 0)
            {
                wrapper.Release();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNaNFloatImage_ShouldRejectWithNonFiniteCode()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        using var mat = new Mat(4, 4, MatType.CV_32FC1, Scalar.All(0));
        mat.Set(0, 0, float.NaN);
        var wrapper = new ImageWrapper(mat.Clone());

        try
        {
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }
        finally
        {
            while (wrapper.RefCount > 0)
            {
                wrapper.Release();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupported32SImage_ShouldRejectWithDepthCode()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        using var mat = new Mat(4, 4, MatType.CV_32SC1, Scalar.All(1));
        var wrapper = new ImageWrapper(mat.Clone());

        try
        {
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }
        finally
        {
            while (wrapper.RefCount > 0)
            {
                wrapper.Release();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupported2ChannelImage_ShouldRejectWithChannelsCode()
    {
        var op = new Operator("test", OperatorType.ResultOutput, 0, 0);
        using var mat = new Mat(4, 4, MatType.CV_8UC2, Scalar.All(1));
        var wrapper = new ImageWrapper(mat.Clone());

        try
        {
            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });
            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
        }
        finally
        {
            while (wrapper.RefCount > 0)
            {
                wrapper.Release();
            }
        }
    }
}
