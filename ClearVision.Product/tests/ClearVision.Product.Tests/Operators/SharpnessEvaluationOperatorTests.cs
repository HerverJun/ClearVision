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

[TestClassification(TestDomain.Measurement, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class SharpnessEvaluationOperatorTests
{
    private readonly SharpnessEvaluationOperator _operator;

    public SharpnessEvaluationOperatorTests()
    {
        _operator = new SharpnessEvaluationOperator(Substitute.For<ILogger<SharpnessEvaluationOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeSharpnessEvaluation()
    {
        _operator.OperatorType.Should().Be(OperatorType.SharpnessEvaluation);
    }

    [Theory]
    [InlineData("Laplacian", 100.0, "NativeIntensitySquared")]
    [InlineData("Brenner", 30.0, "NativeIntensitySquared")]
    [InlineData("Tenengrad", 800.0, "NativeIntensitySquared")]
    [InlineData("SMD", 10.0, "NativeIntensity")]
    public async Task ExecuteAsync_AllFourMethods_ShouldRankSharpImageHigherAndExposeDefaultThresholds(
        string method,
        double expectedDefaultThreshold,
        string expectedScoreUnit)
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = method,
            ["ThresholdMode"] = "PerMethodDefault",
            ["Threshold"] = "NaN", // Must be ignored in PerMethodDefault mode
            ["OutputImagePolicy"] = "None"
        });

        using var sharp = CreatePatternImage();
        using var blur = CreateBlurredPatternImage();

        var sharpResult = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(sharp));
        var blurResult = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(blur));

        sharpResult.IsSuccess.Should().BeTrue(sharpResult.ErrorMessage);
        blurResult.IsSuccess.Should().BeTrue(blurResult.ErrorMessage);
        Convert.ToDouble(sharpResult.OutputData!["Score"]).Should().BeGreaterThan(Convert.ToDouble(blurResult.OutputData!["Score"]));
        Convert.ToDouble(sharpResult.OutputData["ThresholdUsed"]).Should().Be(expectedDefaultThreshold);
        Convert.ToBoolean(sharpResult.OutputData["DecisionReady"]).Should().BeTrue();
        sharpResult.OutputData["ScoreUnit"].Should().Be(expectedScoreUnit);
        sharpResult.OutputData.Should().ContainKey("IsSharp");
        sharpResult.OutputData.Should().NotContainKey("Image");
    }

    [Fact]
    public async Task ExecuteAsync_PerMethodThresholds_ShouldStillRankSharpImageHigher()
    {
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "Laplacian",
            ["ThresholdMode"] = "PerMethodDefault"
        });

        using var sharp = CreatePatternImage();
        using var blur = CreateBlurredPatternImage();

        var sharpResult = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(sharp));
        var blurResult = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(blur));

        try
        {
            sharpResult.IsSuccess.Should().BeTrue(sharpResult.ErrorMessage);
            blurResult.IsSuccess.Should().BeTrue(blurResult.ErrorMessage);
            Convert.ToDouble(sharpResult.OutputData!["Score"]).Should().BeGreaterThan(Convert.ToDouble(blurResult.OutputData!["Score"]));
            sharpResult.OutputData.Should().ContainKeys("ThresholdUsed", "DecisionReady");
        }
        finally
        {
            (sharpResult.OutputData?["Image"] as ImageWrapper)?.Dispose();
            (blurResult.OutputData?["Image"] as ImageWrapper)?.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_ManualThreshold_ShouldExposeStableMarginAndUncertainty()
    {
        using var sharp = CreatePatternImage();
        using var blur = CreateBlurredPatternImage(8.0);

        var probeOp = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "Laplacian",
            ["ThresholdMode"] = "Manual",
            ["Threshold"] = 0.0,
            ["OutputImagePolicy"] = "None"
        });

        var sharpProbe = await _operator.ExecuteAsync(probeOp, TestHelpers.CreateImageInputs(sharp.AddRef()));
        var blurProbe = await _operator.ExecuteAsync(probeOp, TestHelpers.CreateImageInputs(blur.AddRef()));

        var sharpScore = Convert.ToDouble(sharpProbe.OutputData!["Score"]);
        var blurScore = Convert.ToDouble(blurProbe.OutputData!["Score"]);
        var threshold = (sharpScore + blurScore) / 2.0;

        var evalOp = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "Laplacian",
            ["ThresholdMode"] = "Manual",
            ["Threshold"] = threshold
        });

        var sharpResult = await _operator.ExecuteAsync(evalOp, TestHelpers.CreateImageInputs(sharp.AddRef()));
        var blurResult = await _operator.ExecuteAsync(evalOp, TestHelpers.CreateImageInputs(blur.AddRef()));

        try
        {
            sharpResult.IsSuccess.Should().BeTrue(sharpResult.ErrorMessage);
            blurResult.IsSuccess.Should().BeTrue(blurResult.ErrorMessage);
            Convert.ToBoolean(sharpResult.OutputData!["IsSharp"]).Should().BeTrue();
            Convert.ToBoolean(blurResult.OutputData!["IsSharp"]).Should().BeFalse();
            Convert.ToDouble(sharpResult.OutputData["MarginToThreshold"]).Should().BeGreaterThan(0.0);
            Convert.ToDouble(blurResult.OutputData["MarginToThreshold"]).Should().BeLessThan(0.0);
            Convert.ToDouble(sharpResult.OutputData["NormalizedScore"]).Should().BeApproximately(
                Convert.ToDouble(sharpResult.OutputData["Score"]) / threshold,
                1e-6);
            Convert.ToInt32(sharpResult.OutputData["TileCount"]).Should().BeGreaterThan(0);
            Convert.ToDouble(sharpResult.OutputData["UncertaintyPx"]).Should().BeGreaterThanOrEqualTo(0.0);
            sharpScore.Should().BeGreaterThan(blurScore * 3.0);
        }
        finally
        {
            (sharpResult.OutputData?["Image"] as ImageWrapper)?.Dispose();
            (blurResult.OutputData?["Image"] as ImageWrapper)?.Dispose();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task ExecuteAsync_MultiChannelInputs_WithFullOverlayAndPassthrough_ShouldSucceedCleanly(int channels)
    {
        var matType = channels switch
        {
            1 => MatType.CV_8UC1,
            4 => MatType.CV_8UC4,
            _ => MatType.CV_8UC3
        };
        var mat = new Mat(96, 96, matType, Scalar.All(0));
        Cv2.Rectangle(mat, new Rect(20, 20, 50, 50), Scalar.All(240), 2);
        using var wrapper = new ImageWrapper(mat);

        var overlayOp = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "tenengrad",
            ["ThresholdMode"] = "manual",
            ["Threshold"] = 50.0,
            ["RoiX"] = 60,
            ["RoiY"] = 60,
            ["RoiW"] = 100, // Partially past boundary -> clips to 36x36
            ["RoiH"] = 100,
            ["OutputImagePolicy"] = "fulloverlay"
        });

        var overlayResult = await _operator.ExecuteAsync(overlayOp, TestHelpers.CreateImageInputs(wrapper.AddRef()));
        try
        {
            overlayResult.IsSuccess.Should().BeTrue(overlayResult.ErrorMessage);
            var outImage = overlayResult.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImage.MatReadOnly.Channels().Should().Be(channels);
            Convert.ToDouble(overlayResult.OutputData["Score"]).Should().BeGreaterThan(0.0);
        }
        finally
        {
            (overlayResult.OutputData?["Image"] as ImageWrapper)?.Dispose();
        }
    }

    [Fact]
    public async Task ExecuteAsync_RoiOutOfBoundsOrNegativeOrTooSmall_ShouldFailWithClearDiagnostic()
    {
        using var image = CreatePatternImage();

        // 1. RoiX >= Width
        var outOfBoundsOp = CreateOperator(new Dictionary<string, object>
        {
            ["RoiX"] = 200,
            ["RoiY"] = 0,
            ["OutputImagePolicy"] = "None"
        });
        var oobResult = await _operator.ExecuteAsync(outOfBoundsOp, TestHelpers.CreateImageInputs(image.AddRef()));
        oobResult.IsSuccess.Should().BeFalse();
        oobResult.ErrorMessage.Should().Contain("ROI is invalid");

        // 2. Negative RoiX / RoiW
        var negativeRoiOp = CreateOperator(new Dictionary<string, object>
        {
            ["RoiX"] = -5,
            ["OutputImagePolicy"] = "None"
        });
        var negResult = await _operator.ExecuteAsync(negativeRoiOp, TestHelpers.CreateImageInputs(image.AddRef()));
        negResult.IsSuccess.Should().BeFalse();

        // 3. Clipped effective ROI width == 2 (< 3) for Brenner -> structured contract failure with full resolved mode
        var tinyBrennerOp = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "Brenner",
            ["ThresholdMode"] = "PerMethodDefault",
            ["OutputImagePolicy"] = "None",
            ["RoiX"] = 198,
            ["RoiW"] = 0
        });
        var brennerFail = await _operator.ExecuteAsync(tinyBrennerOp, TestHelpers.CreateImageInputs(image.AddRef()));
        brennerFail.IsSuccess.Should().BeFalse();
        brennerFail.ErrorMessage.Should().StartWith("IMAGE_MODE_DEPTH_UNSUPPORTED");
        brennerFail.ErrorMessage.Should().Contain("Mode=Brenner:PerMethodDefault:None");
        brennerFail.ErrorMessage.Should().Contain("CV_8UC3");

        // 4. Clipped effective ROI height == 1 (< 2) for SMD
        var tinySmdOp = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "SMD",
            ["OutputImagePolicy"] = "None",
            ["RoiY"] = 199,
            ["RoiH"] = 0
        });
        var smdFail = await _operator.ExecuteAsync(tinySmdOp, TestHelpers.CreateImageInputs(image.AddRef()));
        smdFail.IsSuccess.Should().BeFalse();
        smdFail.ErrorMessage.Should().StartWith("IMAGE_MODE_DEPTH_UNSUPPORTED");
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData(-10.0)]
    public async Task ExecuteAsync_ManualThresholdInvalid_ShouldFailInsteadOfClampingOrMisreportingMode(object invalidThreshold)
    {
        using var image = CreatePatternImage();
        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = "Laplacian",
            ["ThresholdMode"] = "Manual",
            ["Threshold"] = invalidThreshold,
            ["OutputImagePolicy"] = "None"
        });

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image.AddRef()));
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Threshold must be finite and >= 0");
    }

    [Fact]
    public async Task ExecuteAsync_WithCancelledToken_ShouldThrowOperationCanceledAndReleaseInputRef()
    {
        using var image = CreatePatternImage();
        var sharedInput = image.AddRef();
        image.RefCount.Should().Be(2);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var op = CreateOperator(new Dictionary<string, object> { ["OutputImagePolicy"] = "None" });
        var act = async () => await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(sharedInput), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        image.RefCount.Should().Be(1);
    }

    [Fact]
    public void ValidateParameters_WithInvalidThresholdMode_ShouldReturnInvalid()
    {
        var op = CreateOperator(new Dictionary<string, object> { ["ThresholdMode"] = "Auto" });
        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseParameterNamesAndCv32F_ShouldHonorPolicyAndMethod()
    {
        using var mat32 = new Mat(64, 64, MatType.CV_32FC1, Scalar.All(0.2));
        Cv2.Rectangle(mat32, new Rect(12, 12, 40, 40), Scalar.All(0.9), 2);
        using var image = new ImageWrapper(mat32.Clone());

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["method"] = "Brenner",
            ["outputImagePolicy"] = "None",
            ["thresholdMode"] = "Manual",
            ["threshold"] = 0.01
        });

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image.AddRef()));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Method"].Should().Be("Brenner");
        result.OutputData.Should().NotContainKey("Image");
        result.OutputData["IsSharp"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_WithJsonNullParameters_ShouldFallBackToDefaults()
    {
        using var image = CreatePatternImage();
        using var nullDoc = JsonDocument.Parse("null");
        var jsonNull = nullDoc.RootElement.Clone();

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["Method"] = jsonNull,
            ["OutputImagePolicy"] = jsonNull,
            ["RoiX"] = jsonNull
        });

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image.AddRef()));
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Method"].Should().Be("Laplacian");
        (result.OutputData["Image"] as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_WithCv32FC3GrayscaleOverflow_ShouldFailClosedWithNonFiniteError()
    {
        using var mat = new Mat(16, 16, MatType.CV_32FC3, new Scalar(float.MaxValue, float.MaxValue, float.MaxValue));
        using var image = new ImageWrapper(mat.Clone());

        var op = CreateOperator(new Dictionary<string, object>
        {
            ["OutputImagePolicy"] = "None"
        });

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(image.AddRef()));
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE");
    }

    private static Operator CreateOperator(Dictionary<string, object>? parameters = null)
    {
        var op = new Operator("Sharpness", OperatorType.SharpnessEvaluation, 0, 0);
        if (parameters != null)
        {
            foreach (var (name, value) in parameters)
            {
                op.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
            }
        }

        return op;
    }

    private static ImageWrapper CreatePatternImage()
    {
        var mat = new Mat(200, 200, MatType.CV_8UC3, Scalar.Black);
        Cv2.Line(mat, new Point(10, 10), new Point(190, 10), Scalar.White, 2);
        Cv2.Line(mat, new Point(10, 30), new Point(190, 180), Scalar.White, 2);
        Cv2.Rectangle(mat, new Rect(60, 60, 80, 80), Scalar.White, 2);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateBlurredPatternImage(double sigma = 8.0)
    {
        using var sharp = CreatePatternImage();
        var src = sharp.GetMat();
        var blurred = new Mat();
        Cv2.GaussianBlur(src, blurred, new Size(21, 21), sigma);
        return new ImageWrapper(blurred);
    }
}
