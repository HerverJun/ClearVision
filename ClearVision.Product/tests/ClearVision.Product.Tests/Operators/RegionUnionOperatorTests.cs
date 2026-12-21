using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "Stage12Regression")]
public class RegionUnionOperatorTests
{
    private readonly RegionUnionOperator _sut = new(Substitute.For<ILogger<RegionUnionOperator>>());

    [Fact]
    public void OperatorType_ShouldBeRegionUnion()
    {
        _sut.OperatorType.Should().Be(OperatorType.RegionUnion);
    }

    [Fact]
    public void ValidateParameters_ShouldAcceptEmptyAndRejectUnknownOrDuplicate()
    {
        var valid = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        _sut.ValidateParameters(valid).IsValid.Should().BeTrue();

        var unknown = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        unknown.Parameters.Add(TestHelpers.CreateParameter("UnknownParam", "value", "string"));
        _sut.ValidateParameters(unknown).IsValid.Should().BeFalse();

        var duplicate = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        duplicate.Parameters.Add(TestHelpers.CreateParameter("Dup", 1, "int"));
        duplicate.Parameters.Add(TestHelpers.CreateParameter("dup", 2, "int"));
        _sut.ValidateParameters(duplicate).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingRegion1_ShouldFailClosed()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region2"] = CreateRectangle(0, 0, 5, 5)
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Region1 required");
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingRegion2_ShouldFailClosed()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = CreateRectangle(0, 0, 5, 5)
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Region2 required");
    }

    [Theory]
    [InlineData("Region1")]
    [InlineData("Region2")]
    public async Task ExecuteAsync_WithNonRegionInput_ShouldFailClosed(string portName)
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        var inputs = new Dictionary<string, object>
        {
            ["Region1"] = CreateRectangle(0, 0, 4, 4),
            ["Region2"] = CreateRectangle(2, 2, 4, 4)
        };
        inputs[portName] = "not-a-region";

        var result = await _sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain($"{portName} required");
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseConflictingPorts_ShouldFailClosed()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Region1"] = CreateRectangle(0, 0, 4, 4),
            ["region1"] = CreateRectangle(0, 0, 4, 4),
            ["Region2"] = CreateRectangle(2, 2, 4, 4),
            ["__spatial_context"] = "ctx"
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Ambiguous");
    }

    [Fact]
    public async Task ExecuteAsync_WithOverflowArea_ShouldFailClosedBeforeVisualization()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        var huge1 = new Region([new RunLength(0, 0, int.MaxValue - 1)]);
        var huge2 = new Region([new RunLength(1, 0, 10)]);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = huge1,
            ["Region2"] = huge2
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Int32.MaxValue");
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithTwoRectangles_ShouldReturnUnionAndExpectedKeys()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        var r1 = CreateRectangle(10, 10, 20, 20);
        var r2 = CreateRectangle(20, 18, 20, 20);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = r1,
            ["Region2"] = r2
        });
        try
        {
            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().ContainKeys("Image", "Region", "Area", "Region1Area", "Region2Area", "ProcessingTimeMs");

            var union = result.OutputData!["Region"].Should().BeOfType<Region>().Subject;
            int expectedArea = r1.Area + r2.Area - (10 * 12);
            union.Area.Should().Be(expectedArea);
            result.OutputData["Area"].Should().Be(expectedArea);
            result.OutputData["Region1Area"].Should().Be(r1.Area);
            result.OutputData["Region2Area"].Should().Be(r2.Area);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithEmptyRegions_ShouldReturnStableEmptyOutput()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        var empty = new Region();

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = empty,
            ["Region2"] = empty
        });
        try
        {
            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().ContainKeys("Image", "Region", "Area", "Region1Area", "Region2Area", "ProcessingTimeMs");
            ((Region)result.OutputData!["Region"]).IsEmpty.Should().BeTrue();
            result.OutputData["Area"].Should().Be(0);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithLowercasePorts_ShouldSucceed()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        var r1 = CreateRectangle(0, 0, 10, 10);
        var r2 = CreateRectangle(5, 5, 10, 10);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["region1"] = r1,
            ["region2"] = r2
        });
        try
        {
            result.IsSuccess.Should().BeTrue();
            result.OutputData!["Area"].Should().Be(175);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithFarApartRegions_ShouldPreviewClampedWithoutOom()
    {
        var op = new Operator("RegionUnion", OperatorType.RegionUnion, 0, 0);
        var r1 = CreateRectangle(0, 0, 10, 10);
        var r2 = CreateRectangle(1_000_000, 1_000_000, 10, 10);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = r1,
            ["Region2"] = r2
        });
        try
        {
            result.IsSuccess.Should().BeTrue();
            var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImage.GetMat().Width.Should().Be(RegionUnionCore.MaxPreviewCanvasWidth);
            outImage.GetMat().Height.Should().Be(RegionUnionCore.MaxPreviewCanvasHeight);
            result.OutputData["Area"].Should().Be(200);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    private static Region CreateRectangle(int x, int y, int width, int height)
    {
        var runs = new List<RunLength>(height);
        for (int row = y; row < y + height; row++)
        {
            runs.Add(new RunLength(row, x, x + width - 1));
        }
        return new Region(runs);
    }

    private static void DisposeOutputImage(Dictionary<string, object>? outputData)
    {
        if (outputData?.TryGetValue("Image", out var image) == true && image is ImageWrapper wrapper)
        {
            wrapper.Dispose();
        }
    }

    private sealed class WindowsOnlyFactAttribute : FactAttribute
    {
        public WindowsOnlyFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows OpenCvSharpExtern native runtime.";
            }
        }
    }
}
