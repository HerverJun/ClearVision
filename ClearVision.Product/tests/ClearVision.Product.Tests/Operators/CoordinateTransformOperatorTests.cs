// CoordinateTransformOperatorTests.cs
// CoordinateTransformOperatorTests测试

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Tests.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class CoordinateTransformOperatorTests
{
    private readonly CoordinateTransformOperator _operator;

    public CoordinateTransformOperatorTests()
    {
        _operator = new CoordinateTransformOperator(Substitute.For<ILogger<CoordinateTransformOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeCoordinateTransform()
    {
        _operator.OperatorType.Should().Be(OperatorType.CoordinateTransform);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("测试", OperatorType.CoordinateTransform, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("测试", OperatorType.CoordinateTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("CalibrationData", CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson(), "string"));
        op.Parameters.Add(TestHelpers.CreateParameter("PixelX", 100.0, "double"));
        op.Parameters.Add(TestHelpers.CreateParameter("PixelY", 50.0, "double"));
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);
        inputs["CalibrationData"] = CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson();
        var result = await _operator.ExecuteAsync(op, inputs);
        using var outputImage = result.OutputData?["Image"] as ImageWrapper;
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("测试", OperatorType.CoordinateTransform, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_AcrossSupportedDepthsAndChannels_ShouldAlwaysEmitBgr8OverlayCanvas()
    {
        var calibrationJson = CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson();
        var supportedTypes = new[]
        {
            MatType.CV_8UC1,
            MatType.CV_8UC3,
            MatType.CV_8UC4,
            MatType.CV_16UC1,
            MatType.CV_16UC3,
            MatType.CV_16UC4,
            MatType.CV_32FC1,
            MatType.CV_32FC3,
            MatType.CV_32FC4
        };

        foreach (var matType in supportedTypes)
        {
            var op = new Operator("多深度可视化测试", OperatorType.CoordinateTransform, 0, 0);
            using var mat = new Mat(120, 160, matType, Scalar.All(0));
            using var inputWrapper = new ImageWrapper(mat.Clone());

            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = inputWrapper,
                ["PixelX"] = 80.0,
                ["PixelY"] = 60.0,
                ["CalibrationData"] = calibrationJson
            });

            result.IsSuccess.Should().BeTrue($"{matType} should be admitted and rendered cleanly: {result.ErrorMessage}");
            using var outWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            var outMat = outWrapper.GetMat();
            outMat.Type().Should().Be(MatType.CV_8UC3);
            outMat.Rows.Should().Be(120);
            outMat.Cols.Should().Be(160);

            // 圆心 (80, 60) 应被绘制为红色内圆点 (BGR = 0, 0, 255)，证明单通道/16U/32F 未丢失彩色叠加
            var centerBgr = outMat.At<Vec3b>(60, 80);
            centerBgr.Item2.Should().Be(255);
            centerBgr.Item0.Should().Be(0);
            centerBgr.Item1.Should().Be(0);

            ((double)result.OutputData["PhysicalX"]).Should().BeApproximately(1.6, 1e-12);
            ((double)result.OutputData["PhysicalY"]).Should().BeApproximately(1.2, 1e-12);
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithNonFiniteFloat32OrRejectedImageTypesOrEmptyImage_ShouldFailClosed()
    {
        var calibrationJson = CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson();
        var op = new Operator("非法图像门禁测试", OperatorType.CoordinateTransform, 0, 0);

        // 1. CV_32FC1 containing NaN
        using (var nanMat = new Mat(32, 32, MatType.CV_32FC1, new Scalar(0.5)))
        {
            nanMat.Set(4, 5, float.NaN);
            using var nanWrapper = new ImageWrapper(nanMat.Clone());
            var nanResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = nanWrapper,
                ["PixelX"] = 10.0,
                ["PixelY"] = 10.0,
                ["CalibrationData"] = calibrationJson
            });
            nanResult.IsSuccess.Should().BeFalse();
            nanResult.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
        }

        // 2. CV_64FC1 rejected depth
        using (var doubleMat = new Mat(32, 32, MatType.CV_64FC1, new Scalar(0.5)))
        using (var doubleWrapper = new ImageWrapper(doubleMat.Clone()))
        {
            var depthResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = doubleWrapper,
                ["PixelX"] = 10.0,
                ["PixelY"] = 10.0,
                ["CalibrationData"] = calibrationJson
            });
            depthResult.IsSuccess.Should().BeFalse();
            depthResult.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
        }

        // 3. 2-channel CV_8UC2 rejected channel layout
        using (var twoChMat = new Mat(32, 32, MatType.CV_8UC2, Scalar.All(10)))
        using (var twoChWrapper = new ImageWrapper(twoChMat.Clone()))
        {
            var chResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = twoChWrapper,
                ["PixelX"] = 10.0,
                ["PixelY"] = 10.0,
                ["CalibrationData"] = calibrationJson
            });
            chResult.IsSuccess.Should().BeFalse();
            chResult.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
        }

        // 4. Empty Mat
        using (var emptyWrapper = new ImageWrapper(new Mat()))
        {
            var emptyResult = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = emptyWrapper,
                ["PixelX"] = 10.0,
                ["PixelY"] = 10.0,
                ["CalibrationData"] = calibrationJson
            });
            emptyResult.IsSuccess.Should().BeFalse();
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithHugePixelCoordinatesAndImage_ShouldSkipCircleOverflowAndRenderTextSafely()
    {
        var calibrationJson = CalibrationBundleV2TestData.CreateAcceptedScaleOffsetBundleJson();
        var op = new Operator("超大坐标防溢出测试", OperatorType.CoordinateTransform, 0, 0);

        using var inputWrapper = TestHelpers.CreateGrayTestImage(width: 240, height: 120, value: 0);
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = inputWrapper,
            ["PixelX"] = 1e8,
            ["PixelY"] = -1e12,
            ["CalibrationData"] = calibrationJson
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        using var outWrapper = result.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        var outMat = outWrapper.GetMat();
        outMat.Type().Should().Be(MatType.CV_8UC3);
        ((double)result.OutputData["PhysicalX"]).Should().BeApproximately(2e6, 1e-4);
        ((double)result.OutputData["PhysicalY"]).Should().BeApproximately(-2e10, 1e-1);
    }

    [Fact]
    public async Task ExecuteAsync_HomographyValidAndProjectiveHorizon_ShouldTransformOrFailClosed()
    {
        var homographyBundle = CalibrationBundleV2Json.Serialize(new CalibrationBundleV2
        {
            SchemaVersion = 2,
            CalibrationKind = CalibrationKindV2.PlanarTransform2D,
            TransformModel = TransformModelV2.Homography,
            SourceFrame = "image",
            TargetFrame = "stage",
            Unit = "mm",
            Transform2D = new CalibrationTransform2DV2
            {
                Model = TransformModelV2.Homography,
                Matrix =
                [
                    [0.05, 0.0, 10.0],
                    [0.0, 0.05, 20.0],
                    [0.001, 0.0, -1.0]
                ]
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = true,
                MeanError = 0.01,
                MaxError = 0.02,
                InlierCount = 8,
                TotalSampleCount = 8
            },
            ProducerOperator = nameof(CoordinateTransformOperatorTests)
        });

        var op = new Operator("透视投影端到端测试", OperatorType.CoordinateTransform, 0, 0);

        // Valid point x = 500 => w = -0.5, u = 35, v = 25 => (-70, -50)
        using (var validImg = TestHelpers.CreateTestImage(160, 120))
        {
            var validRes = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = validImg,
                ["PixelX"] = 500.0,
                ["PixelY"] = 100.0,
                ["CalibrationData"] = homographyBundle
            });
            validRes.IsSuccess.Should().BeTrue(validRes.ErrorMessage);
            using var validOut = validRes.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
            ((double)validRes.OutputData["PhysicalX"]).Should().BeApproximately(-70.0, 1e-9);
            ((double)validRes.OutputData["PhysicalY"]).Should().BeApproximately(-50.0, 1e-9);
        }

        // Horizon point x = 1000 => w = 0 => fail closed
        using (var horizonImg = TestHelpers.CreateTestImage(160, 120))
        {
            var horizonRes = await _operator.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Image"] = horizonImg,
                ["PixelX"] = 1000.0,
                ["PixelY"] = 100.0,
                ["CalibrationData"] = homographyBundle
            });
            horizonRes.IsSuccess.Should().BeFalse();
            horizonRes.ErrorMessage.Should().Contain("Projective singularity");
        }
    }

    [Fact]
    public async Task ExecuteAsync_HomographyWithSmallScaleAndLargeRobotOffset_ShouldSucceedEndToEndWithOverlay()
    {
        var offsetHomographyBundle = CalibrationBundleV2Json.Serialize(new CalibrationBundleV2
        {
            SchemaVersion = 2,
            CalibrationKind = CalibrationKindV2.PlanarTransform2D,
            TransformModel = TransformModelV2.Homography,
            SourceFrame = "image",
            TargetFrame = "robot",
            Unit = "mm",
            Transform2D = new CalibrationTransform2DV2
            {
                Model = TransformModelV2.Homography,
                Matrix =
                [
                    [0.01, 0.0, 1000.0],
                    [0.0, 0.01, 0.0],
                    [0.0, 0.0, 1.0]
                ]
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = true,
                MeanError = 0.005,
                MaxError = 0.01,
                InlierCount = 9,
                TotalSampleCount = 9
            },
            ProducerOperator = nameof(CoordinateTransformOperatorTests)
        });

        var op = new Operator("大偏移小比例尺单应测试", OperatorType.CoordinateTransform, 0, 0);
        using var img = TestHelpers.CreateTestImage(240, 240);
        var res = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Image"] = img,
            ["PixelX"] = 100.0,
            ["PixelY"] = 200.0,
            ["CalibrationData"] = offsetHomographyBundle
        });

        res.IsSuccess.Should().BeTrue(res.ErrorMessage);
        using var outImg = res.OutputData!["Image"].Should().BeOfType<ImageWrapper>().Subject;
        ((double)res.OutputData["PhysicalX"]).Should().BeApproximately(1001.0, 1e-12);
        ((double)res.OutputData["PhysicalY"]).Should().BeApproximately(2.0, 1e-12);
    }

    [Fact]
    public async Task ExecuteAsync_WithTranslationRotationSvdRigidBundle_ShouldTransformViaPortAndInlineParam()
    {
        var calOperator = new TranslationRotationCalibrationOperator(
            Substitute.For<ILogger<TranslationRotationCalibrationOperator>>());
        var calOp = new Operator("TR_SVD", OperatorType.TranslationRotationCalibration, 0, 0);
        calOp.Parameters.Add(TestHelpers.CreateParameter("Method", "SVD"));
        calOp.Parameters.Add(TestHelpers.CreateParameter("RobustMode", "None"));
        calOp.Parameters.Add(TestHelpers.CreateParameter(
            "CalibrationPoints",
            """
            [
              {"ImageX":0,"ImageY":0,"RobotX":10,"RobotY":20},
              {"ImageX":100,"ImageY":0,"RobotX":110,"RobotY":20},
              {"ImageX":0,"ImageY":100,"RobotX":10,"RobotY":120},
              {"ImageX":100,"ImageY":100,"RobotX":110,"RobotY":120}
            ]
            """));

        var calRes = await calOperator.ExecuteAsync(calOp, new Dictionary<string, object>());
        calRes.IsSuccess.Should().BeTrue(calRes.ErrorMessage);
        calRes.OutputData!["TransformModel"].Should().Be("Rigid");
        var bundleJson = calRes.OutputData["CalibrationData"].Should().BeOfType<string>().Subject;

        // 1. 通过 CalibrationData 输入端口执行
        var portOp = new Operator("Coord_Port", OperatorType.CoordinateTransform, 0, 0);
        var portRes = await _operator.ExecuteAsync(portOp, new Dictionary<string, object>
        {
            ["PixelX"] = 200.0,
            ["PixelY"] = 200.0,
            ["CalibrationData"] = bundleJson
        });
        portRes.IsSuccess.Should().BeTrue(portRes.ErrorMessage);
        ((double)portRes.OutputData!["PhysicalX"]).Should().BeApproximately(210.0, 1e-9);
        ((double)portRes.OutputData["PhysicalY"]).Should().BeApproximately(220.0, 1e-9);

        // 2. 通过内联 CalibrationData 参数执行
        var paramOp = new Operator("Coord_Param", OperatorType.CoordinateTransform, 0, 0);
        paramOp.Parameters.Add(TestHelpers.CreateParameter("PixelX", "200"));
        paramOp.Parameters.Add(TestHelpers.CreateParameter("PixelY", "200"));
        paramOp.Parameters.Add(TestHelpers.CreateParameter("CalibrationData", bundleJson));
        var paramRes = await _operator.ExecuteAsync(paramOp, new Dictionary<string, object>());
        paramRes.IsSuccess.Should().BeTrue(paramRes.ErrorMessage);
        ((double)paramRes.OutputData!["PhysicalX"]).Should().BeApproximately(210.0, 1e-9);
        ((double)paramRes.OutputData["PhysicalY"]).Should().BeApproximately(220.0, 1e-9);
    }
}
