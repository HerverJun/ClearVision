using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "Stage12Regression")]
public class RegionDifferenceOperatorTests
{
    private readonly RegionDifferenceOperator _sut = new(Substitute.For<ILogger<RegionDifferenceOperator>>());

    [Fact]
    public void OperatorType_ShouldBeRegionDifference()
    {
        _sut.OperatorType.Should().Be(OperatorType.RegionDifference);
    }

    [Fact]
    public void ValidateParameters_ShouldAcceptEmptyAndRejectUnknownOrDuplicate()
    {
        var valid = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);
        _sut.ValidateParameters(valid).IsValid.Should().BeTrue();

        var unknown = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);
        unknown.Parameters.Add(TestHelpers.CreateParameter("Unknown", 1, "int"));
        _sut.ValidateParameters(unknown).IsValid.Should().BeFalse();

        var dup = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);
        dup.Parameters.Add(TestHelpers.CreateParameter("Mode", "a", "string"));
        dup.Parameters.Add(TestHelpers.CreateParameter("mode", "b", "string"));
        _sut.ValidateParameters(dup).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingPorts_ShouldFailClosed()
    {
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);

        var rEmpty = await _sut.ExecuteAsync(op, new Dictionary<string, object>());
        rEmpty.IsSuccess.Should().BeFalse();
        rEmpty.ErrorMessage.Should().Contain("Region1");

        var rMissing2 = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region1"] = new Region() });
        rMissing2.IsSuccess.Should().BeFalse();
        rMissing2.ErrorMessage.Should().Contain("Region2");
    }

    [Theory]
    [InlineData("Region1")]
    [InlineData("Region2")]
    public async Task ExecuteAsync_WithNonRegionInput_ShouldFailClosed(string portName)
    {
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);
        var inputs = new Dictionary<string, object>
        {
            ["Region1"] = new Region(),
            ["Region2"] = new Region()
        };
        inputs[portName] = "invalid-type";

        var result = await _sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(portName);
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseConflictingPorts_ShouldFailClosed()
    {
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Region1"] = new Region(),
            ["region1"] = new Region(),
            ["Region2"] = new Region(),
            ["__spatial_context"] = "ctx"
        };

        var result = await _sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Ambiguous");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnknownParameter_ShouldFailClosed()
    {
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Bogus", true, "bool"));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = new Region(),
            ["Region2"] = new Region()
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Unknown parameter");
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_PunchingHole_ShouldReturnExpectedOutputContract()
    {
        var r1 = CreateRectangle(10, 10, 20, 20);
        var r2 = CreateRectangle(15, 15, 10, 10);
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = r1,
            ["Region2"] = r2
        });
        try
        {
            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().ContainKeys("Image", "Region", "Area", "Region1Area", "Region2Area", "RemovedArea", "ProcessingTimeMs");

            var diff = result.OutputData!["Region"].Should().BeOfType<Region>().Subject;
            diff.Area.Should().Be(300);
            diff.ContainsPoint(12, 12).Should().BeTrue();
            diff.ContainsPoint(20, 20).Should().BeFalse();
            result.OutputData["Area"].Should().Be(300);
            result.OutputData["Region1Area"].Should().Be(400);
            result.OutputData["Region2Area"].Should().Be(100);
            result.OutputData["RemovedArea"].Should().Be(100);

            var outImage = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImage.GetMat().Type().Should().Be(MatType.CV_8UC3);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_SelfDifference_ShouldReturnEmptyRegionAndZeroArea()
    {
        var r = CreateRectangle(5, 5, 10, 10);
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = r,
            ["Region2"] = r
        });
        try
        {
            result.IsSuccess.Should().BeTrue();
            ((Region)result.OutputData!["Region"]).IsEmpty.Should().BeTrue();
            result.OutputData["Area"].Should().Be(0);
            result.OutputData["RemovedArea"].Should().Be(100);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithEmptyRegions_ShouldReturnStableEmptyOutput()
    {
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = new Region(),
            ["Region2"] = new Region()
        });
        try
        {
            result.IsSuccess.Should().BeTrue();
            ((Region)result.OutputData!["Region"]).IsEmpty.Should().BeTrue();
            result.OutputData["Area"].Should().Be(0);
            result.OutputData["Region1Area"].Should().Be(0);
            result.OutputData["Region2Area"].Should().Be(0);
            result.OutputData["RemovedArea"].Should().Be(0);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithLargeSpanRegions_ShouldPreviewClampedWithoutOom()
    {
        var r1 = new Region([
            new RunLength(0, 0, 10),
            new RunLength(100_000, 100_000, 100_010)
        ]);
        var r2 = new Region([
            new RunLength(0, 0, 4)
        ]);
        var op = new Operator("RegionDifference", OperatorType.RegionDifference, 0, 0);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region1"] = r1,
            ["Region2"] = r2
        });
        try
        {
            result.IsSuccess.Should().BeTrue();
            var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImage.GetMat().Width.Should().Be(RegionDifferenceCore.MaxPreviewCanvasWidth);
            outImage.GetMat().Height.Should().Be(RegionDifferenceCore.MaxPreviewCanvasHeight);
            result.OutputData["Area"].Should().Be(17);
            result.OutputData["RemovedArea"].Should().Be(5);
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
