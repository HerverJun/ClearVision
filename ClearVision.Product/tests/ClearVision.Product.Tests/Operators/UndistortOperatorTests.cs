using System.Globalization;
using System.Reflection;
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
public class UndistortOperatorTests
{
    private readonly UndistortOperator _operator;

    public UndistortOperatorTests()
    {
        _operator = new UndistortOperator(Substitute.For<ILogger<UndistortOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeUndistort()
    {
        _operator.OperatorType.Should().Be(OperatorType.Undistort);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_With1dCameraMatrixCalibration_ShouldReturnSuccess()
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson();

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public async Task ExecuteAsync_With2dCameraMatrixCalibration_ShouldReturnSuccess()
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson();

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public async Task ExecuteAsync_WithHealthyCalibration_ShouldEmitRuntimeQualityGateOutputs()
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson();

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        var outputData = result.OutputData!;
        outputData["RuntimeQualityGatePassed"].Should().Be(true);
        outputData["RuntimeQualityGateStatus"].Should().Be("pass");
        outputData["RuntimeDriftRisk"].Should().Be("low");
        outputData["RuntimeQualityMonitoringMode"].Should().Be("heuristic-baseline-only");
        outputData["CalibrationMeanError"].Should().Be(0.11);
        outputData["CalibrationMaxError"].Should().Be(0.23);
        ((string[])outputData["RuntimeQualitySignals"])
            .Should()
            .Contain(signal => signal.Contains("comfortably inside runtime monitoring thresholds.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_WithNearLimitCalibration_ShouldEmitRuntimeWarning()
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CreateCameraBundleWithQuality(meanError: 0.30, maxError: 0.50);

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        var outputData = result.OutputData!;
        outputData["RuntimeQualityGatePassed"].Should().Be(true);
        outputData["RuntimeQualityGateStatus"].Should().Be("warning");
        outputData["RuntimeDriftRisk"].Should().Be("moderate");
        ((string[])outputData["RuntimeQualitySignals"])
            .Should()
            .Contain(signal => signal.Contains("warning threshold", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_WithoutCameraMatrix_ShouldReturnFailure()
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = "{\"DistCoeffs\":[0,0,0,0,0]}";

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Dispose_AfterCachePopulation_ShouldClearRemapCacheAndRejectFurtherExecution()
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        using var image = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson();

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        GetMapCacheCount(_operator).Should().Be(1);

        _operator.Dispose();

        GetMapCacheCount(_operator).Should().Be(0);

        using var imageAfterDispose = TestHelpers.CreateTestImage(width: 320, height: 240);
        var inputsAfterDispose = TestHelpers.CreateImageInputs(imageAfterDispose);
        inputsAfterDispose["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson();

        var afterDispose = await _operator.ExecuteAsync(op, inputsAfterDispose);

        afterDispose.IsSuccess.Should().BeFalse();
        afterDispose.ErrorMessage.Should().Contain(nameof(UndistortOperator));
    }

    [Fact]
    public async Task ExecuteAsync_WhenUseLutIsFalse_ShouldBypassCacheAndIgnoreInvalidLutCacheSize()
    {
        var op = CreateConfiguredOperator(useLut: false, lutCacheSize: 0);
        using var image = CreatePatternImage(160, 120, MatType.CV_8UC3);
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = image.AddRef(),
            ["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(width: 160, height: 120)
        };

        var result = await _operator.ExecuteAsync(op, inputs);
        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["UseLutAcceleration"].Should().Be(false);
            result.OutputData["Applied"].Should().Be(true);
            GetMapCacheCount(_operator).Should().Be(0);
            _operator.TrackedLutAccessKeyCount.Should().Be(0);
        }
        finally
        {
            DisposeImageOutput(result);
        }
    }

    [Fact]
    public async Task ExecuteAsync_LutEvictionAndDynamicShrink_ShouldBoundCacheAndAccessOrderTracking()
    {
        // Populate 4 distinct focal-length bundles with LutCacheSize = 3
        foreach (var fx in new[] { 480.0, 495.0, 510.0, 525.0 })
        {
            var op = CreateConfiguredOperator(useLut: true, lutCacheSize: 3);
            using var img = CreatePatternImage(160, 120, MatType.CV_8UC1);
            var res = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = img.AddRef(),
                ["CalibrationData"] = CreatePinholeBundleWithFocal(fx, width: 160, height: 120)
            });
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);
            DisposeImageOutput(res);
        }

        _operator.CachedLutCount.Should().Be(3);
        _operator.TrackedLutAccessKeyCount.Should().Be(3);

        // Shrink LutCacheSize from 3 -> 1 on an already-cached bundle (fx = 525.0)
        var shrinkOp = CreateConfiguredOperator(useLut: true, lutCacheSize: 1);
        using (var img = CreatePatternImage(160, 120, MatType.CV_8UC1))
        {
            var res = await _operator.ExecuteAsync(shrinkOp, new Dictionary<string, object>
            {
                ["Image"] = img.AddRef(),
                ["CalibrationData"] = CreatePinholeBundleWithFocal(525.0, width: 160, height: 120)
            });
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);
            DisposeImageOutput(res);
        }

        _operator.CachedLutCount.Should().Be(1);
        _operator.TrackedLutAccessKeyCount.Should().Be(1);
        _operator.RetiredCacheEntryCount.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithIdenticalIntrinsicsAndDifferentJsonWhitespaceOrInlineParam_ShouldReuseSingleCacheEntry()
    {
        var prettyJson = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(width: 160, height: 120);
        var compactJson = """
            {"schemaVersion":2,"bundleId":"compact-variant","calibrationKind":"cameraIntrinsics","transformModel":"none","sourceFrame":"image","targetFrame":"imageUndistorted","imageSize":{"width":160,"height":120},"intrinsics":{"cameraMatrix":[[500.0,-0.0,80.0],[0.0,500.0,60.0],[0.0,0.0,1.0]]},"distortion":{"model":"brownConrady","coefficients":[0.1,0.01,0.0,-0.0,0.0]},"quality":{"accepted":true,"meanError":0.15,"maxError":0.28,"diagnostics":["reformatted"]}}
            """;

        var opPort = CreateConfiguredOperator(useLut: true, lutCacheSize: 8);
        using (var img1 = CreatePatternImage(160, 120, MatType.CV_8UC3))
        {
            var res1 = await _operator.ExecuteAsync(opPort, new Dictionary<string, object>
            {
                ["Image"] = img1.AddRef(),
                ["CalibrationData"] = prettyJson
            });
            res1.IsSuccess.Should().BeTrue(res1.ErrorMessage);
            DisposeImageOutput(res1);
        }

        // Inline CalibrationData parameter fallback with compact JSON whitespace
        var opInline = CreateConfiguredOperator(useLut: true, lutCacheSize: 8, inlineCalibrationData: compactJson);
        using (var img2 = CreatePatternImage(160, 120, MatType.CV_8UC3))
        {
            var res2 = await _operator.ExecuteAsync(opInline, new Dictionary<string, object>
            {
                ["Image"] = img2.AddRef()
            });
            res2.IsSuccess.Should().BeTrue(res2.ErrorMessage);
            DisposeImageOutput(res2);
        }

        GetMapCacheCount(_operator).Should().Be(1);
        _operator.TrackedLutAccessKeyCount.Should().Be(1);
    }

    [Theory]
    [InlineData(4, "CV_8U")]
    [InlineData(1, "CV_16U")]
    [InlineData(3, "CV_16U")]
    [InlineData(1, "CV_32F")]
    [InlineData(3, "CV_32F")]
    [InlineData(4, "CV_32F")]
    public async Task ExecuteAsync_WithBgra16UAnd32FImages_ShouldPreserveDepthAndChannelCount(int channels, string depthName)
    {
        var matType = (depthName, channels) switch
        {
            ("CV_8U", 4) => MatType.CV_8UC4,
            ("CV_16U", 1) => MatType.CV_16UC1,
            ("CV_16U", 3) => MatType.CV_16UC3,
            ("CV_32F", 1) => MatType.CV_32FC1,
            ("CV_32F", 3) => MatType.CV_32FC3,
            _ => MatType.CV_32FC4
        };

        var op = CreateConfiguredOperator(useLut: true, lutCacheSize: 4);
        using var src = CreatePatternImage(160, 120, matType);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = src.AddRef(),
            ["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(width: 160, height: 120)
        });

        try
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var outImage = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            outImage.MatReadOnly.Width.Should().Be(160);
            outImage.MatReadOnly.Height.Should().Be(120);
            outImage.MatReadOnly.Channels().Should().Be(channels);
            outImage.MatReadOnly.Type().Should().Be(matType);
        }
        finally
        {
            DisposeImageOutput(result);
        }
    }

    private static Operator CreateConfiguredOperator(bool useLut, int lutCacheSize, string? inlineCalibrationData = null)
    {
        var op = new Operator("Undistort", OperatorType.Undistort, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("UseLut", useLut, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("LutCacheSize", lutCacheSize, "int"));
        if (inlineCalibrationData != null)
        {
            op.AddParameter(TestHelpers.CreateParameter("CalibrationData", inlineCalibrationData, "string"));
        }

        return op;
    }

    private static ImageWrapper CreatePatternImage(int width, int height, MatType matType)
    {
        var mat = new Mat(height, width, matType, Scalar.All(32));
        Cv2.Rectangle(mat, new Rect(width / 4, height / 4, width / 2, height / 2), Scalar.All(200), -1);
        return new ImageWrapper(mat);
    }

    private static string CreatePinholeBundleWithFocal(double fx, int width, int height)
    {
        var fxText = fx.ToString("R", CultureInfo.InvariantCulture);
        return CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson(width: width, height: height)
            .Replace("[500.0, 0.0,", $"[{fxText}, 0.0,", StringComparison.Ordinal);
    }

    private static void DisposeImageOutput(OperatorExecutionOutput result)
    {
        if (result.OutputData != null &&
            result.OutputData.TryGetValue("Image", out var imgObj) &&
            imgObj is ImageWrapper wrapper)
        {
            wrapper.Dispose();
        }
    }

    private static string CreateCameraBundleWithQuality(double meanError, double maxError)
    {
        var meanText = meanError.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var maxText = maxError.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        return CalibrationBundleV2TestData.CreateAcceptedCameraBundleJson()
            .Replace("\"meanError\": 0.11", $"\"meanError\": {meanText}", StringComparison.Ordinal)
            .Replace("\"maxError\": 0.23", $"\"maxError\": {maxText}", StringComparison.Ordinal);
    }

    private static int GetMapCacheCount(UndistortOperator @operator)
    {
        var field = typeof(UndistortOperator).GetField("_mapCache", BindingFlags.Instance | BindingFlags.NonPublic);
        field.Should().NotBeNull();

        var cache = field!.GetValue(@operator);
        var countProperty = cache!.GetType().GetProperty("Count");
        countProperty.Should().NotBeNull();

        return (int)countProperty!.GetValue(cache)!;
    }
}
