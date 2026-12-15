using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class ArcCaliperOperatorTests
{
    private readonly ArcCaliperOperator _sut = new(Substitute.For<ILogger<ArcCaliperOperator>>());

    [Theory]
    [InlineData("CV_8UC1")]
    [InlineData("CV_8UC3")]
    [InlineData("CV_8UC4")]
    [InlineData("CV_16UC1")]
    [InlineData("CV_16UC4")]
    [InlineData("CV_32FC1")]
    [InlineData("CV_32FC3")]
    public async Task ExecuteAsync_AcrossBitDepthsAndChannels_ShouldDetectSubpixelMeasuredRadius(string format)
    {
        const double trueRadius = 52.35;
        using var mat = CreateSmoothDiskImage(width: 220, height: 220, cx: 110.0, cy: 110.0, trueRadius: trueRadius, format: format);
        using var wrapper = new ImageWrapper(mat.Clone());

        var op = CreateOperator(("AngleStep", 5.0), ("SearchHalfLength", 6.0));
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = wrapper,
            ["CenterX"] = 110,
            ["CenterY"] = 110,
            ["Radius"] = 50,
            ["StartAngle"] = 15.0,
            ["EndAngle"] = 165.0,
            ["Transition"] = "negative"
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var points = result.OutputData!["Points"].Should().BeOfType<List<ArcCaliperPoint>>().Subject;
        points.Count.Should().Be(31);
        Convert.ToInt32(result.OutputData["Count"]).Should().Be(points.Count);
        Convert.ToDouble(result.OutputData["AverageContrast"]).Should().BeGreaterThan(6.0);

        var meanRadius = points.Average(static p => p.Radius);
        meanRadius.Should().BeApproximately(trueRadius, 0.2);
        points.Should().OnlyContain(p => Math.Abs(p.Radius - trueRadius) < 0.35);

        using var visWrapper = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        visWrapper.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
    }

    [Fact]
    public async Task ExecuteAsync_FullCircle360Degrees_ShouldNotDuplicateSeamPoint_WhileOpenArcKeepsEndpoints()
    {
        using var mat = CreateSmoothDiskImage(220, 220, 110.0, 110.0, 55.0, "CV_8UC1");
        using var fullWrapper = new ImageWrapper(mat.Clone());

        var op = CreateOperator(("AngleStep", 5.0));
        var fullResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = fullWrapper,
            ["CenterX"] = 110,
            ["CenterY"] = 110,
            ["Radius"] = 55,
            ["StartAngle"] = 0.0,
            ["EndAngle"] = 360.0,
            ["Transition"] = "negative"
        });

        fullResult.IsSuccess.Should().BeTrue(fullResult.ErrorMessage);
        using var fullVis = fullResult.OutputData!["Image"] as IDisposable;
        var fullPoints = fullResult.OutputData["Points"].Should().BeOfType<List<ArcCaliperPoint>>().Subject;
        fullPoints.Should().HaveCount(72);
        fullPoints[0].Angle.Should().BeApproximately(0.0, 1e-9);
        fullPoints[^1].Angle.Should().BeApproximately(355.0, 1e-9);

        for (var i = 0; i < fullPoints.Count; i++)
        {
            for (var j = i + 1; j < fullPoints.Count; j++)
            {
                var dist = Math.Sqrt(
                    Math.Pow(fullPoints[i].X - fullPoints[j].X, 2) +
                    Math.Pow(fullPoints[i].Y - fullPoints[j].Y, 2));
                dist.Should().BeGreaterThan(2.0);
            }
        }

        using var openWrapper = new ImageWrapper(mat.Clone());
        var openResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = openWrapper,
            ["CenterX"] = 110,
            ["CenterY"] = 110,
            ["Radius"] = 55,
            ["StartAngle"] = 0.0,
            ["EndAngle"] = 90.0,
            ["Transition"] = "negative"
        });

        openResult.IsSuccess.Should().BeTrue(openResult.ErrorMessage);
        using var openVis = openResult.OutputData!["Image"] as IDisposable;
        var openPoints = openResult.OutputData["Points"].Should().BeOfType<List<ArcCaliperPoint>>().Subject;
        openPoints.Should().HaveCount(19);
        openPoints[0].Angle.Should().BeApproximately(0.0, 1e-9);
        openPoints[^1].Angle.Should().BeApproximately(90.0, 1e-9);
    }

    [Theory]
    [InlineData("Innermost", 54.0)]
    [InlineData("Outermost", 64.0)]
    [InlineData("Strongest", 64.0)]
    [InlineData("ClosestToNominal", 54.0)]
    public async Task ExecuteAsync_ConcentricDoubleStepRing_ShouldSelectExpectedEdgeBySelectionMode(
        string selectionMode,
        double expectedRadius)
    {
        using var mat = CreateConcentricTwoStepImage(
            width: 240, height: 240, cx: 120.0, cy: 120.0, innerRadius: 54.0, outerRadius: 64.0);
        using var wrapper = new ImageWrapper(mat.Clone());

        var op = CreateOperator(
            ("AngleStep", 10.0),
            ("SearchHalfLength", 12.0),
            ("SelectionMode", selectionMode));

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = wrapper,
            ["CenterX"] = 120,
            ["CenterY"] = 120,
            ["Radius"] = 57,
            ["StartAngle"] = 0.0,
            ["EndAngle"] = 360.0,
            ["Transition"] = "positive"
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var ringVis = result.OutputData!["Image"] as IDisposable;
        var points = result.OutputData["Points"].Should().BeOfType<List<ArcCaliperPoint>>().Subject;
        points.Should().HaveCount(36);
        points.Average(static p => p.Radius).Should().BeApproximately(expectedRadius, 0.35);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidTransitionMalformedInputsNonFiniteFloatOrFlatImage_ShouldBehaveSafely()
    {
        using var mat = CreateSmoothDiskImage(200, 200, 100.0, 100.0, 50.0, "CV_8UC1");

        // Misspelled Transition must fail instead of silently acting as Both
        using (var w1 = new ImageWrapper(mat.Clone()))
        {
            var badTransition = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
            {
                ["Image"] = w1,
                ["CenterX"] = 100,
                ["CenterY"] = 100,
                ["Radius"] = 50,
                ["Transition"] = "positiv"
            });
            badTransition.IsSuccess.Should().BeFalse();
            badTransition.ErrorMessage.Should().Contain("Transition");
        }

        // Fractional Radius string must fail instead of silently falling back
        using (var w2 = new ImageWrapper(mat.Clone()))
        {
            var fractionalRadius = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
            {
                ["Image"] = w2,
                ["CenterX"] = 100,
                ["CenterY"] = 100,
                ["Radius"] = "50.5"
            });
            fractionalRadius.IsSuccess.Should().BeFalse();
            fractionalRadius.ErrorMessage.Should().Contain("Radius");
        }

        // Out-of-range SearchHalfLength pushing band outside image must fail with "sampling region"
        using (var w3 = new ImageWrapper(mat.Clone()))
        {
            var outOfRegion = await _sut.ExecuteAsync(
                CreateOperator(("SearchHalfLength", 120.0)),
                new Dictionary<string, object>
                {
                    ["Image"] = w3,
                    ["CenterX"] = 100,
                    ["CenterY"] = 100,
                    ["Radius"] = 50
                });
            outOfRegion.IsSuccess.Should().BeFalse();
            outOfRegion.ErrorMessage.Should().Contain("sampling region");
        }

        // CV_32FC1 with NaN must be rejected fail-closed by runtime image contract
        using (var nanMat = new Mat(100, 100, MatType.CV_32FC1, Scalar.All(0.5)))
        {
            nanMat.Set(50, 50, float.NaN);
            using var nanWrapper = new ImageWrapper(nanMat.Clone());
            var nanResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
            {
                ["Image"] = nanWrapper
            });
            nanResult.IsSuccess.Should().BeFalse();
            nanResult.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }

        // Constant flat CV_16UC1 image maps to 0f without false edge detections
        using (var flat16 = new Mat(160, 160, MatType.CV_16UC1, Scalar.All(12345)))
        using (var flatWrapper = new ImageWrapper(flat16.Clone()))
        {
            var flatResult = await _sut.ExecuteAsync(CreateOperator(), new Dictionary<string, object>
            {
                ["Image"] = flatWrapper,
                ["CenterX"] = 80,
                ["CenterY"] = 80,
                ["Radius"] = 40
            });
            flatResult.IsSuccess.Should().BeTrue(flatResult.ErrorMessage);
            using var flatVis = flatResult.OutputData!["Image"] as IDisposable;
            Convert.ToInt32(flatResult.OutputData["Count"]).Should().Be(0);
        }
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("ArcCaliper", OperatorType.ArcCaliper, 0, 0);
        foreach (var (name, value) in parameters)
        {
            op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
        }

        return op;
    }

    private static Mat CreateSmoothDiskImage(
        int width, int height, double cx, double cy, double trueRadius, string format)
    {
        using var floatGray = new Mat(height, width, MatType.CV_32FC1);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var r = Math.Sqrt(((x - cx) * (x - cx)) + ((y - cy) * (y - cy)));
                // Smooth bright disk (0.85 inside -> 0.15 outside) for subpixel radial step
                var normalized = 0.15 + (0.70 * 0.5 * (1.0 - Math.Tanh((r - trueRadius) / 0.9)));
                floatGray.Set(y, x, (float)normalized);
            }
        }

        return format switch
        {
            "CV_8UC1" => ConvertScaled(floatGray, MatType.CV_8UC1, 255.0),
            "CV_8UC3" => ToMultiChannel(ConvertScaled(floatGray, MatType.CV_8UC1, 255.0), ColorConversionCodes.GRAY2BGR, disposeInput: true),
            "CV_8UC4" => ToMultiChannel(ConvertScaled(floatGray, MatType.CV_8UC1, 255.0), ColorConversionCodes.GRAY2BGRA, disposeInput: true),
            "CV_16UC1" => ConvertScaled(floatGray, MatType.CV_16UC1, 40000.0),
            "CV_16UC4" => ToMultiChannel(ConvertScaled(floatGray, MatType.CV_16UC1, 40000.0), ColorConversionCodes.GRAY2BGRA, disposeInput: true),
            "CV_32FC1" => floatGray.Clone(),
            "CV_32FC3" => ToMultiChannel(floatGray, ColorConversionCodes.GRAY2BGR, disposeInput: false),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null)
        };
    }

    private static Mat CreateConcentricTwoStepImage(
        int width, int height, double cx, double cy, double innerRadius, double outerRadius)
    {
        var mat = new Mat(height, width, MatType.CV_8UC1);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var r = Math.Sqrt(((x - cx) * (x - cx)) + ((y - cy) * (y - cy)));
                var stepInner = 0.5 * (1.0 + Math.Tanh((r - innerRadius) / 0.8));
                var stepOuter = 0.5 * (1.0 + Math.Tanh((r - outerRadius) / 0.8));
                // 30 -> 110 (jump 80) at innerRadius, 110 -> 250 (jump 140) at outerRadius
                var intensity = 30.0 + (80.0 * stepInner) + (140.0 * stepOuter);
                mat.Set(y, x, (byte)Math.Clamp((int)Math.Round(intensity), 0, 255));
            }
        }

        return mat;
    }

    private static Mat ConvertScaled(Mat src, MatType targetType, double scale)
    {
        var dst = new Mat();
        src.ConvertTo(dst, targetType, scale);
        return dst;
    }

    private static Mat ToMultiChannel(Mat singleChannel, ColorConversionCodes code, bool disposeInput)
    {
        try
        {
            var dst = new Mat();
            Cv2.CvtColor(singleChannel, dst, code);
            return dst;
        }
        finally
        {
            if (disposeInput)
            {
                singleChannel.Dispose();
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithFarOffScreenCenterAndLargeRadius_ShouldMeasureAndRenderWithoutFixedPointOverflow()
    {
        using var mat = new Mat(220, 220, MatType.CV_8UC1, new Scalar(30));
        Cv2.Rectangle(mat, new Rect(0, 0, 112, 220), new Scalar(220), -1);
        using var wrapper = new ImageWrapper(mat.Clone());

        var op = CreateOperator(("AngleStep", 0.1), ("SearchHalfLength", 6.0));
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = wrapper,
            ["CenterX"] = -40000,
            ["CenterY"] = 110,
            ["Radius"] = 40112,
            ["StartAngle"] = -0.05,
            ["EndAngle"] = 0.05,
            ["Transition"] = "negative"
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var vis = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        vis.MatReadOnly.Type().Should().Be(MatType.CV_8UC3);
        var points = result.OutputData["Points"].Should().BeOfType<List<ArcCaliperPoint>>().Subject;
        points.Should().NotBeEmpty();
        points[0].Radius.Should().BeApproximately(40111.5, 1.5);
    }
}
