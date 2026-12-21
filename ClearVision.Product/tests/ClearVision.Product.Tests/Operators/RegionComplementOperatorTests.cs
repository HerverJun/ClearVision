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
public class RegionComplementOperatorTests
{
    private readonly RegionComplementOperator _sut = new(Substitute.For<ILogger<RegionComplementOperator>>());

    [Fact]
    public void ValidateParameters_WithEmptyParameters_ShouldBeValid()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);

        _sut.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithUnknownParameter_ShouldBeInvalid()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Bogus", 1, "int"));

        var validation = _sut.ValidateParameters(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Contain(e => e.Contains("Bogus"));
    }

    [Fact]
    public async Task ExecuteAsync_WithoutRegion_ShouldFailClosed()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Region required");
    }

    [Fact]
    public async Task ExecuteAsync_WithWrongRegionInputType_ShouldFailClosed()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = "not-a-region" });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Region required");
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseConflictingPortKeys_ShouldFailClosed()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Region"] = new Region(),
            ["region"] = new Region(),
            ["__spatial_context"] = "ctx"
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Ambiguous");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(true)]
    [InlineData(10.5)]
    [InlineData("invalid")]
    public async Task ExecuteAsync_WithInvalidExplicitImageWidth_ShouldFailClosed(object invalidWidth)
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = new Region([new RunLength(1, 2, 4)]),
            ["ImageWidth"] = invalidWidth,
            ["ImageHeight"] = 10
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("ImageWidth");
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithExplicitBounds_ShouldReturnExactKeysAndAreas()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);
        var region = new Region(
        [
            new RunLength(1, 2, 6),
            new RunLength(1, 4, 8) // overlapping run on same row
        ]);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["ImageWidth"] = 10,
            ["ImageHeight"] = 4
        });
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData.Should().ContainKeys("Image", "Region", "Area", "InputArea", "ClippedInputArea", "TotalArea", "FillRatio", "ProcessingTimeMs");
            result.OutputData!["ClippedInputArea"].Should().Be(7);
            result.OutputData["Area"].Should().Be(33);
            result.OutputData["TotalArea"].Should().Be(40);
            ((double)result.OutputData["FillRatio"]).Should().BeApproximately(7.0 / 40.0, 1e-12);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithReferenceImage_ShouldDeriveDimensionsAndAllowSingleSideOverride()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);
        var region = new Region([new RunLength(2, 2, 5)]);

        using var bg1 = new Mat(40, 50, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var wrapper1 = new ImageWrapper(bg1.Clone());
        var resDerived = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper1
        });
        try
        {
            resDerived.IsSuccess.Should().BeTrue(resDerived.ErrorMessage);
            resDerived.OutputData!["TotalArea"].Should().Be(50 * 40);
            resDerived.OutputData["ClippedInputArea"].Should().Be(4);
            resDerived.OutputData["Area"].Should().Be(50 * 40 - 4);
        }
        finally
        {
            DisposeOutputImage(resDerived.OutputData);
        }

        using var bg2 = new Mat(40, 50, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var wrapper2 = new ImageWrapper(bg2.Clone());
        var resOverride = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper2,
            ["ImageWidth"] = 30
        });
        try
        {
            resOverride.IsSuccess.Should().BeTrue(resOverride.ErrorMessage);
            resOverride.OutputData!["TotalArea"].Should().Be(30 * 40);
            resOverride.OutputData["Area"].Should().Be(30 * 40 - 4);
        }
        finally
        {
            DisposeOutputImage(resOverride.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithSupportedMultiDepthReferenceImages_ShouldRenderBgr8Canvas()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);
        var region = new Region([new RunLength(4, 4, 10), new RunLength(5, 4, 10)]);

        var specs = new[]
        {
            (MatType.CV_8UC3, new Scalar(20, 40, 60)),
            (MatType.CV_16SC3, new Scalar(-100, 200, 300)),
            (MatType.CV_32FC1, Scalar.All(0.5)),
            (MatType.CV_64FC4, new Scalar(0.2, 0.3, 0.4, 1.0))
        };

        foreach (var (matType, fill) in specs)
        {
            using var bg = new Mat(24, 24, matType, fill);
            using var wrapper = new ImageWrapper(bg.Clone());
            var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Region"] = region,
                ["Image"] = wrapper
            });
            try
            {
                result.IsSuccess.Should().BeTrue($"{matType}: {result.ErrorMessage}");
                var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
                outImage.GetMat().Type().Should().Be(MatType.CV_8UC3);
            }
            finally
            {
                DisposeOutputImage(result.OutputData);
            }
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithNonFiniteFloatReferenceImages_ShouldFailClosed()
    {
        var op = new Operator("RegionComplement", OperatorType.RegionComplement, 0, 0);
        var region = new Region([new RunLength(2, 2, 5)]);

        using var mat32f = new Mat(16, 16, MatType.CV_32FC1, Scalar.All(0.5));
        mat32f.Set(2, 2, float.NaN);
        using var wrapper32f = new ImageWrapper(mat32f.Clone());
        var res32f = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper32f
        });
        res32f.IsSuccess.Should().BeFalse();
        res32f.ErrorMessage.Should().Contain(RegionComplementCore.FailureCodeNonFiniteInput);

        using var mat64f = new Mat(16, 16, MatType.CV_64FC1, Scalar.All(0.5));
        mat64f.Set(3, 3, double.PositiveInfinity);
        using var wrapper64f = new ImageWrapper(mat64f.Clone());
        var res64f = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper64f
        });
        res64f.IsSuccess.Should().BeFalse();
        res64f.ErrorMessage.Should().Contain(RegionComplementCore.FailureCodeNonFiniteInput);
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

    private sealed class WindowsOnlyTheoryAttribute : TheoryAttribute
    {
        public WindowsOnlyTheoryAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows OpenCvSharpExtern native runtime.";
            }
        }
    }
}
