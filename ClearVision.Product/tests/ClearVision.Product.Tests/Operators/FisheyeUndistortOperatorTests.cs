using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Tests.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class FisheyeUndistortOperatorTests : IDisposable
{
    private readonly FisheyeUndistortOperator _operator;

    public FisheyeUndistortOperatorTests()
    {
        _operator = new FisheyeUndistortOperator(Substitute.For<ILogger<FisheyeUndistortOperator>>());
    }

    public void Dispose()
    {
        _operator.Dispose();
    }

    [Fact]
    public void OperatorType_ShouldBeFisheyeUndistort()
    {
        _operator.OperatorType.Should().Be(OperatorType.FisheyeUndistort);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithoutCalibrationData_ShouldReturnFailure()
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidFisheyeCalibration_ShouldReturnSuccess()
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true);

        var result = await _operator.ExecuteAsync(op, inputs);
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData.Should().ContainKey("Image");
            result.OutputData.Should().ContainKey("UndistortedImage");
        }
        finally
        {
            DisposeImageOutputs(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithHealthyFisheyeCalibration_ShouldEmitRuntimeQualityGateOutputs()
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true);

        var result = await _operator.ExecuteAsync(op, inputs);
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var outputData = result.OutputData!;
            outputData["RuntimeQualityGatePassed"].Should().Be(true);
            outputData["RuntimeQualityGateStatus"].Should().Be("pass");
            outputData["RuntimeDriftRisk"].Should().Be("low");
            outputData["RuntimeQualityMonitoringMode"].Should().Be("heuristic-baseline-only");
            outputData["CalibrationMeanError"].Should().Be(0.11);
            outputData["CalibrationMaxError"].Should().Be(0.23);
        }
        finally
        {
            DisposeImageOutputs(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithPoorFisheyeCalibration_ShouldEmitRuntimeFailureSignal()
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CreateFisheyeBundleWithQuality(meanError: 0.40, maxError: 0.70);

        var result = await _operator.ExecuteAsync(op, inputs);
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var outputData = result.OutputData!;
            outputData["RuntimeQualityGatePassed"].Should().Be(false);
            outputData["RuntimeQualityGateStatus"].Should().Be("fail");
            outputData["RuntimeDriftRisk"].Should().Be("high");
            ((string[])outputData["RuntimeQualitySignals"])
                .Should()
                .Contain(signal => signal.Contains("fail threshold", StringComparison.Ordinal));
        }
        finally
        {
            DisposeImageOutputs(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithStandardCalibration_ShouldReturnFailure()
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson();

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_LutHitBalanceRefreshDynamicShrinkAndBypass_ShouldManageCacheDeterministically()
    {
        var calibJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 160, height: 120);

        // 1. First execution with Balance=0.0 populates 1 LUT entry; second execution hits existing entry
        for (var i = 0; i < 2; i++)
        {
            var opHit = CreateConfiguredOperator(useLut: true, lutCacheSize: 3, balance: 0.0, sizeFactor: 1.0);
            using var img = CreateCheckerPatternImage(160, 120, MatType.CV_8UC3);
            var res = await _operator.ExecuteAsync(opHit, new Dictionary<string, object>
            {
                ["Image"] = img.AddRef(),
                ["CalibrationData"] = calibJson
            });
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);
            DisposeImageOutputs(res);
        }

        _operator.CachedLutCount.Should().Be(1);

        // 2. Switching Balance across >3 values under lutCacheSize=3 refreshes LUT and bounds both cache and access-order tracking
        foreach (var balance in new[] { 0.25, 0.5, 0.50004 })
        {
            var opSwitch = CreateConfiguredOperator(useLut: true, lutCacheSize: 3, balance: balance, sizeFactor: 1.0);
            using var img = CreateCheckerPatternImage(160, 120, MatType.CV_8UC3);
            var res = await _operator.ExecuteAsync(opSwitch, new Dictionary<string, object>
            {
                ["Image"] = img.AddRef(),
                ["CalibrationData"] = calibJson
            });
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);
            res.OutputData!["Balance"].Should().Be(balance);
            DisposeImageOutputs(res);
        }

        _operator.CachedLutCount.Should().Be(3);
        _operator.TrackedLutAccessKeyCount.Should().Be(3);

        // 3. Dynamically shrinking LutCacheSize from 3 -> 1 on an ALREADY cached key must trim excess entries and access-order keys immediately
        var opShrinkOnHit = CreateConfiguredOperator(useLut: true, lutCacheSize: 1, balance: 0.50004, sizeFactor: 1.0);
        using (var img = CreateCheckerPatternImage(160, 120, MatType.CV_8UC3))
        {
            var res = await _operator.ExecuteAsync(opShrinkOnHit, new Dictionary<string, object>
            {
                ["Image"] = img.AddRef(),
                ["CalibrationData"] = calibJson
            });
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);
            DisposeImageOutputs(res);
        }

        _operator.CachedLutCount.Should().Be(1);
        _operator.TrackedLutAccessKeyCount.Should().Be(1);
        _operator.RetiredCacheEntryCount.Should().Be(0);

        // 4. UseLut=false bypasses LUT cache and ignores out-of-range LutCacheSize
        var opNoLut = CreateConfiguredOperator(useLut: false, lutCacheSize: 0, balance: 1.0, sizeFactor: 1.0);
        using (var img = CreateCheckerPatternImage(160, 120, MatType.CV_8UC3))
        {
            var res = await _operator.ExecuteAsync(opNoLut, new Dictionary<string, object>
            {
                ["Image"] = img.AddRef(),
                ["CalibrationData"] = calibJson
            });
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);
            res.OutputData!["UseLutAcceleration"].Should().Be(false);
            DisposeImageOutputs(res);
        }

        _operator.CachedLutCount.Should().Be(1, "UseLut=false must not add new entries to LUT cache");
    }

    [Theory]
    [InlineData(1, 1.0, 160, 120)]
    [InlineData(3, 0.5, 80, 60)]
    [InlineData(4, 1.5, 240, 180)]
    public async Task ExecuteAsync_SingleAndMultiChannelImages_ShouldPreserveChannelsAndApplySizeFactor(
        int channels,
        double sizeFactor,
        int expectedWidth,
        int expectedHeight)
    {
        var matType = channels switch
        {
            1 => MatType.CV_8UC1,
            3 => MatType.CV_8UC3,
            _ => MatType.CV_8UC4
        };
        var calibJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 160, height: 120);
        var op = CreateConfiguredOperator(useLut: true, lutCacheSize: 4, balance: 0.25, sizeFactor: sizeFactor);
        using var src = CreateCheckerPatternImage(160, 120, matType);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.AddRef(),
            ["CalibrationData"] = calibJson
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var outShared = result.OutputData["UndistortedImage"].Should().BeOfType<ImageWrapper>().Subject;

            outImage.MatReadOnly.Width.Should().Be(expectedWidth);
            outImage.MatReadOnly.Height.Should().Be(expectedHeight);
            outImage.MatReadOnly.Channels().Should().Be(channels);
            outShared.MatReadOnly.Size().Should().Be(new Size(expectedWidth, expectedHeight));
        }
        finally
        {
            DisposeImageOutputs(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidIntrinsicsDistortionOrDegenerateOutputSize_ShouldReturnFailure()
    {
        using var image = TestHelpers.CreateTestImage(width: 160, height: 120);
        var validJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 160, height: 120);

        // Non-positive focal length fx <= 0
        var nonPositiveFxJson = validJson.Replace("[500.0, 0.0, 80]", "[-500.0, 0.0, 80]", StringComparison.Ordinal);
        var resBadFx = await _operator.ExecuteAsync(
            new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0),
            new Dictionary<string, object> { ["Image"] = image.AddRef(), ["CalibrationData"] = nonPositiveFxJson });
        resBadFx.IsSuccess.Should().BeFalse();

        // Singular / non-upper-triangular camera matrix
        var singularKJson = validJson
            .Replace("[500.0, 0.0, 80]", "[500.0, 500.0, 80]", StringComparison.Ordinal)
            .Replace("[0.0, 500.0, 60]", "[500.0, 500.0, 60]", StringComparison.Ordinal);
        var resSingular = await _operator.ExecuteAsync(
            new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0),
            new Dictionary<string, object> { ["Image"] = image.AddRef(), ["CalibrationData"] = singularKJson });
        resSingular.IsSuccess.Should().BeFalse();

        // Non-4 Kannala-Brandt distortion vector
        var badDistJson = validJson.Replace("[0.1,0.01,0.0,0.0]", "[0.1,0.01,0.0]", StringComparison.Ordinal);
        var resBadDist = await _operator.ExecuteAsync(
            new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0),
            new Dictionary<string, object> { ["Image"] = image.AddRef(), ["CalibrationData"] = badDistJson });
        resBadDist.IsSuccess.Should().BeFalse();

        // Degenerate output target size rounding to 0 (4x4 image * 0.1 = 0.4 -> 0)
        using var tinyImage = TestHelpers.CreateTestImage(width: 4, height: 4);
        var tinyCalibJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 4, height: 4);
        var tinyOp = CreateConfiguredOperator(useLut: true, lutCacheSize: 2, balance: 0.0, sizeFactor: 0.1);
        var resDegenerate = await _operator.ExecuteAsync(
            tinyOp,
            new Dictionary<string, object> { ["Image"] = tinyImage.AddRef(), ["CalibrationData"] = tinyCalibJson });
        resDegenerate.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithCancelledToken_ShouldThrowOperationCanceledException()
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 160, height: 120);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 160, height: 120);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => _operator.ExecuteAsync(op, inputs, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void ValidateParameters_WithValidBalance_ShouldBeValid()
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Balance", 0.5));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidBalance_ShouldBeInvalid()
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("Balance", 1.5)); // 超出范围

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("CV_16UC3", 160, 120)]
    [InlineData("CV_16SC3", 160, 120)]
    [InlineData("CV_32FC3", 160, 120)]
    [InlineData("CV_64FC3", 160, 120)]
    [InlineData("CV_64FC4", 160, 120)]
    public async Task ExecuteAsync_WithAdmittedHighDepthImages_ShouldPreserveDepthAndChannels(string matTypeName, int width, int height)
    {
        var matType = ResolveMatType(matTypeName);
        var calibJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: width, height: height);
        var op = CreateConfiguredOperator(useLut: true, lutCacheSize: 4, balance: 0.2, sizeFactor: 1.0);
        using var mat = new Mat(height, width, matType, Scalar.All(42));
        using var src = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.AddRef(),
            ["CalibrationData"] = calibJson
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImage.MatReadOnly.Depth().Should().Be(matType.Depth);
            outImage.MatReadOnly.Channels().Should().Be(matType.Channels);
            outImage.MatReadOnly.Size().Should().Be(new Size(width, height));
        }
        finally
        {
            DisposeImageOutputs(result);
        }
    }

    [Theory]
    [InlineData("CV_32FC3", double.NaN)]
    [InlineData("CV_32FC1", double.PositiveInfinity)]
    [InlineData("CV_64FC3", double.NaN)]
    [InlineData("CV_64FC1", double.NegativeInfinity)]
    public async Task ExecuteAsync_WithNonFiniteFloatingPointImage_ShouldRejectWithImageNonFiniteInput(string matTypeName, double badValue)
    {
        var matType = ResolveMatType(matTypeName);
        var calibJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 32, height: 24);
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        using var mat = new Mat(24, 32, matType, Scalar.All(1.0));
        if (matType.Depth == MatType.CV_32F)
            mat.Set(0, 0, (float)badValue);
        else
            mat.Set(0, 0, badValue);
        using var src = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.AddRef(),
            ["CalibrationData"] = calibJson
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Theory]
    [InlineData("CV_8SC1", "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_32SC3", "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_8UC2", "IMAGE_CHANNELS_UNSUPPORTED")]
    public async Task ExecuteAsync_WithRejectedContractDepthOrChannels_ShouldFailWithContractCode(string matTypeName, string expectedCode)
    {
        var matType = ResolveMatType(matTypeName);
        var calibJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 32, height: 24);
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        using var mat = new Mat(24, 32, matType, Scalar.All(5));
        using var src = new ImageWrapper(mat);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.AddRef(),
            ["CalibrationData"] = calibJson
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(expectedCode);
    }

    private static MatType ResolveMatType(string name) => name switch
    {
        "CV_16UC3" => MatType.CV_16UC3,
        "CV_16SC3" => MatType.CV_16SC3,
        "CV_32FC1" => MatType.CV_32FC1,
        "CV_32FC3" => MatType.CV_32FC3,
        "CV_64FC1" => MatType.CV_64FC1,
        "CV_64FC3" => MatType.CV_64FC3,
        "CV_64FC4" => MatType.CV_64FC4,
        "CV_8SC1" => MatType.CV_8SC1,
        "CV_32SC3" => MatType.CV_32SC3,
        "CV_8UC2" => MatType.CV_8UC2,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unsupported test MatType")
    };

    [Fact]
    public async Task ExecuteAsync_WithMixedCasePortsParameterKeysAndSpatialContext_ShouldSucceed()
    {
        var calibJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 64, height: 48);
        var op = CreateConfiguredOperator(useLut: true, lutCacheSize: 2, balance: 0.1, sizeFactor: 1.0);
        using var src = CreateCheckerPatternImage(64, 48, MatType.CV_8UC3);

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["image"] = src.AddRef(),
            ["calibrationdata"] = calibJson,
            ["Balance"] = 0.1,
            ["UseLut"] = true,
            ["__spatial_context__"] = new object()
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData.Should().ContainKey("Image");
            result.OutputData.Should().ContainKey("UndistortedImage");
        }
        finally
        {
            DisposeImageOutputs(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_DualOutputPorts_ShouldSupportIndependentDisposeInEitherOrder()
    {
        var calibJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true, width: 64, height: 48);
        var op = CreateConfiguredOperator(useLut: true, lutCacheSize: 2, balance: 0.0, sizeFactor: 1.0);
        using var src = CreateCheckerPatternImage(64, 48, MatType.CV_8UC3);

        var result1 = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.AddRef(),
            ["CalibrationData"] = calibJson
        });
        result1.IsSuccess.Should().BeTrue(result1.ErrorMessage);
        var primary1 = result1.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var shared1 = result1.OutputData["UndistortedImage"].Should().BeOfType<ImageWrapper>().Subject;
        primary1.Dispose();
        shared1.MatReadOnly.Size().Should().Be(new Size(64, 48));
        shared1.Dispose();

        var result2 = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.AddRef(),
            ["CalibrationData"] = calibJson
        });
        result2.IsSuccess.Should().BeTrue(result2.ErrorMessage);
        var primary2 = result2.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var shared2 = result2.OutputData["UndistortedImage"].Should().BeOfType<ImageWrapper>().Subject;
        shared2.Dispose();
        primary2.MatReadOnly.Size().Should().Be(new Size(64, 48));
        primary2.Dispose();
    }

    private static Operator CreateConfiguredOperator(bool useLut, int lutCacheSize, double balance, double sizeFactor)
    {
        var op = new Operator("FisheyeUndistort", OperatorType.FisheyeUndistort, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("UseLut", useLut, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("LutCacheSize", lutCacheSize, "int"));
        op.AddParameter(TestHelpers.CreateParameter("Balance", balance, "double"));
        op.AddParameter(TestHelpers.CreateParameter("NewImageSizeFactor", sizeFactor, "double"));
        return op;
    }

    private static ImageWrapper CreateCheckerPatternImage(int width, int height, MatType matType)
    {
        var mat = new Mat(height, width, matType, Scalar.All(30));
        Cv2.Rectangle(mat, new Rect(width / 4, height / 4, width / 2, height / 2), Scalar.All(220), -1);
        return new ImageWrapper(mat);
    }

    private static void DisposeImageOutputs(OperatorExecutionOutput result)
    {
        if (result.OutputData == null)
        {
            return;
        }

        if (result.OutputData.TryGetValue("UndistortedImage", out var undistorted) && undistorted is ImageWrapper sharedView)
        {
            sharedView.Dispose();
        }

        if (result.OutputData.TryGetValue("Image", out var primary) && primary is ImageWrapper rootImage)
        {
            rootImage.Dispose();
        }
    }

    private static string CreateFisheyeBundleWithQuality(double meanError, double maxError)
    {
        var meanText = meanError.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var maxText = maxError.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        return CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(fisheye: true)
            .Replace("\"meanError\": 0.11", $"\"meanError\": {meanText}", StringComparison.Ordinal)
            .Replace("\"maxError\": 0.23", $"\"maxError\": {maxText}", StringComparison.Ordinal);
    }
}
