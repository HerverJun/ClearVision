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
public class RegionClosingOperatorTests
{
    private readonly RegionClosingOperator _sut = new(Substitute.For<ILogger<RegionClosingOperator>>());

    [Fact]
    public void ValidateParameters_ShouldAcceptValidAndRejectInvalid()
    {
        var valid = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        valid.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "Ellipse", "enum"));
        valid.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 5, "int"));
        valid.Parameters.Add(TestHelpers.CreateParameter("KernelHeight", 5, "int"));
        _sut.ValidateParameters(valid).IsValid.Should().BeTrue();

        var invalidShape = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        invalidShape.Parameters.Add(TestHelpers.CreateParameter("KernelShape", "Hexagon", "enum"));
        _sut.ValidateParameters(invalidShape).IsValid.Should().BeFalse();

        var invalidSize = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        invalidSize.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 100, "int"));
        _sut.ValidateParameters(invalidSize).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithoutRegion_ShouldFailClosedWithChineseGuidance()
    {
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("当前缺少 Region");
        result.ErrorMessage.Should().Contain("BinaryImageToRegion");
    }

    [Fact]
    public async Task ExecuteAsync_WithNonRegionInput_ShouldFailClosed()
    {
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = "not-a-region" });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Region");
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithoutReferenceImage_ShouldFillHoleAndReturnExpectedKeys()
    {
        var region = CreateRegionWithHole();
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("KernelWidth", 5, "int"));
        op.Parameters.Add(TestHelpers.CreateParameter("KernelHeight", 5, "int"));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = region });
        try
        {
            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().ContainKeys("Image", "Region", "OriginalArea", "Area", "AreaChange", "ProcessingTimeMs", "Kernel");

            var closed = result.OutputData!["Region"].Should().BeOfType<Region>().Subject;
            closed.Area.Should().BeGreaterThan(region.Area);
            closed.ContainsPoint(12, 12).Should().BeTrue();
            result.OutputData["OriginalArea"].Should().Be(region.Area);
            result.OutputData["Area"].Should().Be(closed.Area);
            result.OutputData["AreaChange"].Should().Be(closed.Area - region.Area);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithSupportedReferenceImages_ShouldReturnBgr8Visualization()
    {
        var region = CreateRectangle(10, 10, 20, 20);
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);

        using var gray8 = new Mat(60, 60, MatType.CV_8UC1, new Scalar(80));
        using var bgr8 = new Mat(60, 60, MatType.CV_8UC3, new Scalar(20, 40, 60));
        using var gray16 = new Mat(60, 60, MatType.CV_16UC1, new Scalar(1000));
        using var s16c3 = new Mat(60, 60, MatType.CV_16SC3, new Scalar(-50, 100, 200));
        using var f32c1 = new Mat(60, 60, MatType.CV_32FC1, new Scalar(0.5));
        using var f64c3 = new Mat(60, 60, MatType.CV_64FC3, new Scalar(0.1, 0.2, 0.3));
        using var f64c4 = new Mat(60, 60, MatType.CV_64FC4, new Scalar(0.2, 0.3, 0.4, 1.0));

        foreach (var mat in new[] { gray8, bgr8, gray16, s16c3, f32c1, f64c3, f64c4 })
        {
            using var wrapper = new ImageWrapper(mat.Clone());
            var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Region"] = region,
                ["Image"] = wrapper
            });
            try
            {
                result.IsSuccess.Should().BeTrue($"{mat.Type()}: {result.ErrorMessage}");
                var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
                outImage.GetMat().Type().Should().Be(MatType.CV_8UC3);
                outImage.GetMat().Width.Should().Be(60);
                outImage.GetMat().Height.Should().Be(60);
            }
            finally
            {
                DisposeOutputImage(result.OutputData);
            }
        }
    }

    [WindowsOnlyTheory]
    [InlineData("CV_32FC1", true)]
    [InlineData("CV_64FC1", false)]
    public async Task ExecuteAsync_WithNonFiniteFloatReferenceImage_ShouldFailClosed(string typeName, bool useNaN)
    {
        var region = CreateRectangle(5, 5, 10, 10);
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        using var mat = typeName == "CV_32FC1"
            ? new Mat(30, 30, MatType.CV_32FC1, Scalar.All(0.5))
            : new Mat(30, 30, MatType.CV_64FC1, Scalar.All(0.5));

        if (typeName == "CV_32FC1")
        {
            mat.Set(5, 5, useNaN ? float.NaN : float.PositiveInfinity);
        }
        else
        {
            mat.Set(5, 5, useNaN ? double.NaN : double.PositiveInfinity);
        }

        using var wrapper = new ImageWrapper(mat.Clone());
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(RegionClosingCore.FailureCodeNonFiniteInput);
    }

    [WindowsOnlyTheory]
    [InlineData("CV_8SC1")]
    [InlineData("CV_8UC2")]
    public async Task ExecuteAsync_WithUnsupportedReferenceImageContract_ShouldFailClosed(string matTypeName)
    {
        var region = CreateRectangle(5, 5, 10, 10);
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        var matType = matTypeName == "CV_8SC1" ? MatType.CV_8SC1 : MatType.CV_8UC2;
        using var mat = new Mat(30, 30, matType, Scalar.All(0));
        using var wrapper = new ImageWrapper(mat.Clone());

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Region"] = region,
            ["Image"] = wrapper
        });

        result.IsSuccess.Should().BeFalse();
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithEmptyRegion_ShouldReturnStableEmptyOutput()
    {
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = new Region() });
        try
        {
            result.IsSuccess.Should().BeTrue();
            result.OutputData.Should().ContainKeys("Image", "Region", "Area", "Message");
            ((Region)result.OutputData!["Region"]).IsEmpty.Should().BeTrue();
            result.OutputData["Area"].Should().Be(0);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithLargeSpanRegion_ShouldPreviewClampedWithoutOom()
    {
        var region = new Region([
            new RunLength(0, 0, 5),
            new RunLength(100_000, 100_000, 100_005)
        ]);
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object> { ["Region"] = region });
        try
        {
            result.IsSuccess.Should().BeTrue();
            var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImage.GetMat().Width.Should().Be(RegionClosingCore.MaxPreviewCanvasWidth);
            outImage.GetMat().Height.Should().Be(RegionClosingCore.MaxPreviewCanvasHeight);
            var closed = result.OutputData["Region"].Should().BeOfType<Region>().Subject;
            closed.Area.Should().Be(12);
        }
        finally
        {
            DisposeOutputImage(result.OutputData);
        }
    }

    [WindowsOnlyFact]
    public async Task ExecuteAsync_WithLowercasePorts_ShouldNormalizeAndSucceed()
    {
        var region = CreateRectangle(8, 8, 12, 12);
        var op = new Operator("RegionClosing", OperatorType.RegionClosing, 0, 0);
        var inputs = new Dictionary<string, object> { ["region"] = region };

        var result = await _sut.ExecuteAsync(op, inputs);
        try
        {
            result.IsSuccess.Should().BeTrue();
            inputs.Should().ContainKey("Region");
            inputs.Should().NotContainKey("region");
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

    private static Region CreateRegionWithHole()
    {
        var runs = new List<RunLength>();
        for (int y = 8; y <= 16; y++)
        {
            if (y is 11 or 12)
            {
                runs.Add(new RunLength(y, 8, 10));
                runs.Add(new RunLength(y, 13, 16));
            }
            else
            {
                runs.Add(new RunLength(y, 8, 16));
            }
        }
        return new Region(runs).MergeAdjacentRuns();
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
