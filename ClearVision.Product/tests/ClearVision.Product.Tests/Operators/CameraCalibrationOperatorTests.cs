using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class CameraCalibrationOperatorTests
{
    private readonly CameraCalibrationOperator _operator;

    public CameraCalibrationOperatorTests()
    {
        _operator = new CameraCalibrationOperator(Substitute.For<ILogger<CameraCalibrationOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeCameraCalibration()
    {
        _operator.OperatorType.Should().Be(OperatorType.CameraCalibration);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("PatternType", "InvalidBoard")]
    [InlineData("Mode", "UnknownMode")]
    [InlineData("DetectorMode", "UnknownDetector")]
    [InlineData("DistortionProfile", "Fisheye16")]
    [InlineData("OutlierRejectionMode", "RansacMagic")]
    public async Task ExecuteAsync_WithInvalidEnumOption_ShouldFailParameterValidationBeforeExecution(
        string paramName,
        string invalidValue)
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue, "string"));

        var result = await _operator.ExecuteAsync(op, null);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(paramName);
    }

    [Fact]
    public async Task ExecuteAsync_SingleImage_ShouldOutputCalibrationData()
    {
        var op = CreateSingleImageOperator();

        using var chessboard = CreateChessboardImage(9, 6, 40);
        var inputs = TestHelpers.CreateImageInputs(chessboard);
        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("CalibrationData");
        result.OutputData.Should().ContainKey("DetectorUsed");

        var calibrationJson = result.OutputData!["CalibrationData"].ToString();
        calibrationJson.Should().NotBeNullOrWhiteSpace();

        using var doc = JsonDocument.Parse(calibrationJson!);
        var root = doc.RootElement;

        root.GetProperty("schemaVersion").GetInt32().Should().Be(2);
        root.GetProperty("transformModel").GetString().Should().Be("preview");
        root.GetProperty("quality").GetProperty("accepted").GetBoolean().Should().BeFalse();
        CalibrationAssetCandidateAssertions.ShouldMatchGovernedSavePayload(
            result.OutputData!,
            "camera-calibration-asset");
    }

    [Fact]
    public async Task ExecuteAsync_SingleImage_AsymmetricCircleGrid_ShouldDetectPattern()
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("PatternType", "AsymmetricCircleGrid", "string"));
        op.AddParameter(TestHelpers.CreateParameter("BoardWidth", 4, "int"));
        op.AddParameter(TestHelpers.CreateParameter("BoardHeight", 11, "int"));
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", 20.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Mode", "SingleImage", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "camera-calibration-asset", "string"));

        using var circleBoard = CreateAsymmetricCircleGridImage(cols: 4, rows: 11, stepPx: 36, radiusPx: 11);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(circleBoard));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Found"].Should().Be(true);
        Convert.ToInt32(result.OutputData["CornerCount"]).Should().Be(44);
        result.OutputData["DetectorUsed"].Should().Be("AsymmetricCircleGrid");
    }

    [Fact]
    public async Task ExecuteAsync_FolderCalibration_WithSyntheticDataset_ShouldProduceAcceptedBundle()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"camera-calib-{Guid.NewGuid():N}");
        var imageFolder = Path.Combine(tempRoot, "images");
        var outputPath = Path.Combine(tempRoot, "camera_bundle.json");
        Directory.CreateDirectory(imageFolder);

        try
        {
            CreateSyntheticCalibrationDataset(imageFolder, boardWidth: 9, boardHeight: 6, squareSizeMm: 25.0);
            var op = CreateFolderCalibrationOperator(imageFolder, outputPath);

            var result = await _operator.ExecuteAsync(op, null);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData.Should().NotBeNull();
            result.OutputData!["Accepted"].Should().Be(true);
            Convert.ToDouble(result.OutputData["ReprojectionError"]).Should().BeLessThanOrEqualTo(0.35);
            Convert.ToDouble(result.OutputData["MaxReprojectionError"]).Should().BeLessThanOrEqualTo(0.60);
            Convert.ToInt32(result.OutputData["ImageCount"]).Should().BeGreaterOrEqualTo(12);
            Assert.IsType<double[]>(result.OutputData["PerViewErrors"]).Length.Should().BeGreaterOrEqualTo(12);
            result.OutputData.Should().ContainKey("CoverageRatio");
            result.OutputData.Should().ContainKey("CornersCovered");
            result.OutputData.Should().ContainKey("MaxTiltDeg");
            result.OutputData.Should().ContainKey("EffectiveDistortionProfile");
            File.Exists(outputPath).Should().BeFalse("calibration operators must not persist raw client paths");
            CalibrationAssetCandidateAssertions.ShouldMatchGovernedSavePayload(
                result.OutputData!,
                "camera-calibration-asset");

            var calibrationJson = result.OutputData["CalibrationData"].ToString();
            calibrationJson.Should().NotBeNullOrWhiteSpace();
            using var doc = JsonDocument.Parse(calibrationJson!);
            doc.RootElement.GetProperty("quality").GetProperty("accepted").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("quality").GetProperty("meanError").GetDouble().Should().BeLessThanOrEqualTo(0.35);
            doc.RootElement.GetProperty("quality").GetProperty("maxError").GetDouble().Should().BeLessThanOrEqualTo(0.60);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_FolderCalibration_WithMultiTierWarpedOutliers_IterativeMadShouldOutperformLegacy()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"camera-calib-mad-{Guid.NewGuid():N}");
        var imageFolder = Path.Combine(tempRoot, "images");
        Directory.CreateDirectory(imageFolder);

        try
        {
            // 14 张正常视图 + 2 张双阶卷帘快门畸变脏图（~2.85 px 与 ~0.79 px）：
            // SinglePassLegacy 因极端值拉高均值产生掩蔽效应，漏放第二张脏图导致验收失败；
            // IterativeMad 基于中位数绝对偏差能完整剔除全部 2 张脏图并通过质量门禁。
            CreateSyntheticCalibrationDataset(imageFolder, boardWidth: 9, boardHeight: 6, squareSizeMm: 25.0);
            WriteRollingShutterWarpedOutlierBoard(
                Path.Combine(imageFolder, "view_015_outlier_severe.png"),
                boardWidth: 9,
                boardHeight: 6,
                squareSizeMm: 25.0,
                rotation: new Vec3d(0.05, -0.05, 0.01),
                translation: new Vec3d(-100, -50, 1240),
                waveAmplitudePx: 7.5f);
            WriteRollingShutterWarpedOutlierBoard(
                Path.Combine(imageFolder, "view_016_outlier_masked.png"),
                boardWidth: 9,
                boardHeight: 6,
                squareSizeMm: 25.0,
                rotation: new Vec3d(-0.06, 0.04, -0.02),
                translation: new Vec3d(90, 50, 1260),
                waveAmplitudePx: 2.0f);

            var legacyOp = CreateFolderCalibrationOperator(imageFolder, Path.Combine(tempRoot, "ignored_legacy.json"));
            legacyOp.AddParameter(TestHelpers.CreateParameter("OutlierRejectionMode", "SinglePassLegacy", "string"));
            var legacyResult = await _operator.ExecuteAsync(legacyOp, null);

            legacyResult.IsSuccess.Should().BeTrue(legacyResult.ErrorMessage);
            Convert.ToInt32(legacyResult.OutputData!["RejectedOutlierCount"]).Should().Be(1);
            legacyResult.OutputData["Accepted"].Should().Be(false);

            var madOp = CreateFolderCalibrationOperator(imageFolder, Path.Combine(tempRoot, "ignored_mad.json"));
            madOp.AddParameter(TestHelpers.CreateParameter("OutlierRejectionMode", "IterativeMad", "string"));
            var madResult = await _operator.ExecuteAsync(madOp, null);

            madResult.IsSuccess.Should().BeTrue(madResult.ErrorMessage);
            Convert.ToInt32(madResult.OutputData!["RejectedOutlierCount"]).Should().Be(2);
            madResult.OutputData["Accepted"].Should().Be(true);
            Convert.ToDouble(madResult.OutputData["MaxReprojectionError"]).Should().BeLessThanOrEqualTo(0.60);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_FolderCalibration_WithEnableHealthGate_ShouldRejectPoorCoverageDataset()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"camera-calib-health-{Guid.NewGuid():N}");
        var imageFolder = Path.Combine(tempRoot, "images");
        Directory.CreateDirectory(imageFolder);

        try
        {
            // 现有合成数据集倾角仅 2-7 度且四角未覆盖，开启健康度门禁应拦截“假绿灯”
            CreateSyntheticCalibrationDataset(imageFolder, boardWidth: 9, boardHeight: 6, squareSizeMm: 25.0);
            var op = CreateFolderCalibrationOperator(imageFolder, Path.Combine(tempRoot, "ignored.json"));
            op.AddParameter(TestHelpers.CreateParameter("EnableHealthGate", true, "bool"));
            op.AddParameter(TestHelpers.CreateParameter("DistortionProfile", "Auto", "string"));

            var result = await _operator.ExecuteAsync(op, null);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["Accepted"].Should().Be(false);
            result.OutputData["HealthPassed"].Should().Be(false);
            result.OutputData["EffectiveDistortionProfile"].Should().Be("Standard4_FixK3");
            Convert.ToDouble(result.OutputData["ReprojectionError"]).Should().BeLessThanOrEqualTo(0.35);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_FolderCalibration_WithRational8Profile_ShouldProduceRuntimeCompatibleBundle()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"camera-calib-rat8-{Guid.NewGuid():N}");
        var imageFolder = Path.Combine(tempRoot, "images");
        Directory.CreateDirectory(imageFolder);

        try
        {
            CreateSyntheticCalibrationDataset(imageFolder, boardWidth: 9, boardHeight: 6, squareSizeMm: 25.0);
            var op = CreateFolderCalibrationOperator(imageFolder, Path.Combine(tempRoot, "ignored.json"));
            op.AddParameter(TestHelpers.CreateParameter("DistortionProfile", "Rational8", "string"));
            op.AddParameter(TestHelpers.CreateParameter("OutlierRejectionMode", "IterativeMad", "string"));

            var result = await _operator.ExecuteAsync(op, null);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["EffectiveDistortionProfile"].Should().Be("Rational8");
            var calibrationJson = result.OutputData["CalibrationData"].ToString()!;
            using var doc = JsonDocument.Parse(calibrationJson);
            doc.RootElement.GetProperty("distortion").GetProperty("coefficients").GetArrayLength().Should().Be(8);

            // 验证下游 IntrinsicsCalibrationRuntimeFactory 能无损加载 8 参数畸变束
            var loaded = IntrinsicsCalibrationRuntimeFactory.TryCreate(
                calibrationJson,
                CalibrationKindV2.CameraIntrinsics,
                new[] { DistortionModelV2.BrownConrady },
                out var runtime,
                out var error);
            using (runtime)
            {
                loaded.Should().BeTrue(error);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ValidateParameters_Default_ShouldBeValid()
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("PatternType", "InvalidBoard")]
    [InlineData("Mode", "UnknownMode")]
    [InlineData("DetectorMode", "UnknownDetector")]
    [InlineData("DistortionProfile", "Fisheye16")]
    [InlineData("OutlierRejectionMode", "RansacMagic")]
    public void ValidateParameters_WithInvalidEnumOption_ShouldReturnInvalid(string paramName, string invalidValue)
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue, "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(1000.1)]
    public void ValidateParameters_WithInvalidSquareSize_ShouldReturnInvalid(double invalidSquareSize)
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", invalidSquareSize, "double"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("not-a-number")]
    public void ValidateParameters_WithStringifiedNonFiniteSquareSize_ShouldReturnInvalid(string nonFiniteText)
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", nonFiniteText, "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithNewSupportedOptions_ShouldBeValid()
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("PatternType", "AsymmetricCircleGrid", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DetectorMode", "SectorBasedSB", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DistortionProfile", "Rational8", "string"));
        op.AddParameter(TestHelpers.CreateParameter("OutlierRejectionMode", "IterativeMad", "string"));
        op.AddParameter(TestHelpers.CreateParameter("EnableHealthGate", true, "bool"));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidMinValidImages_ShouldFailValidation()
    {
        var op = CreateSingleImageOperator();
        op.AddParameter(TestHelpers.CreateParameter("MinValidImages", 2, "int"));

        var result = await _operator.ExecuteAsync(op, null);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("MinValidImages");
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseInsensitiveImagePort_ShouldFail()
    {
        var op = CreateSingleImageOperator();
        using var mat = new Mat(64, 64, MatType.CV_8UC1, Scalar.All(128));
        using var img1 = new ImageWrapper(mat.Clone());
        using var img2 = new ImageWrapper(mat.Clone());
        var inputs = new Dictionary<string, object>
        {
            ["Image"] = img1,
            ["image"] = img2
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Image");
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseImagePort_ShouldNormalizeAndSucceed()
    {
        var op = CreateSingleImageOperator();
        using var chessboard = CreateChessboardImage(9, 6, 40);
        chessboard.AddRef();
        var inputs = new Dictionary<string, object> { ["image"] = chessboard };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Found"].Should().Be(true);
    }

    [Theory]
    [InlineData("CV_16U", 1)]
    [InlineData("CV_16S", 3)]
    [InlineData("CV_32F", 3)]
    [InlineData("CV_64F", 3)]
    public async Task ExecuteAsync_SingleImage_MultiDepthAndMultiChannel_ShouldDetectChessboardSafely(string depthName, int channels)
    {
        var op = CreateSingleImageOperator();
        using var baseImg = CreateChessboardImage(9, 6, 40);
        using var converted = ConvertTestMat(baseImg.GetMat(), depthName, channels);
        using var wrapper = new ImageWrapper(converted.Clone());
        wrapper.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Found"].Should().Be(true);
        Convert.ToInt32(result.OutputData["CornerCount"]).Should().Be(54);
    }

    [Fact]
    public async Task ExecuteAsync_SingleImage_FloatWithNaN_ShouldRejectNonFinite()
    {
        var op = CreateSingleImageOperator();
        using var mat = new Mat(64, 64, MatType.CV_32FC1, Scalar.All(10.0));
        mat.Set(5, 5, float.NaN);
        using var wrapper = new ImageWrapper(mat.Clone());
        wrapper.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_SingleImage_DoubleColorWithInfinity_ShouldRejectNonFinite()
    {
        var op = CreateSingleImageOperator();
        using var mat = new Mat(64, 64, MatType.CV_64FC3, new Scalar(10.0, 20.0, 30.0));
        mat.Set(3, 3, new Vec3d(1.0, double.PositiveInfinity, 3.0));
        using var wrapper = new ImageWrapper(mat.Clone());
        wrapper.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_SingleImage_CV32S_ShouldRejectUnsupportedDepth()
    {
        var op = CreateSingleImageOperator();
        using var mat = new Mat(64, 64, MatType.CV_32SC1, Scalar.All(100));
        using var wrapper = new ImageWrapper(mat.Clone());
        wrapper.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public async Task ExecuteAsync_SingleImage_TwoChannel_ShouldRejectUnsupportedChannels()
    {
        var op = CreateSingleImageOperator();
        using var mat = new Mat(64, 64, MatType.CV_8UC2, Scalar.All(100));
        using var wrapper = new ImageWrapper(mat.Clone());
        wrapper.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Image"] = wrapper });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
    }

    private static Mat ConvertTestMat(Mat bgr8, string depthName, int channels)
    {
        var targetDepth = depthName switch
        {
            "CV_16U" => MatType.CV_16U,
            "CV_16S" => MatType.CV_16S,
            "CV_32F" => MatType.CV_32F,
            "CV_64F" => MatType.CV_64F,
            _ => throw new ArgumentOutOfRangeException(nameof(depthName))
        };
        var scale = depthName switch
        {
            "CV_16U" => 257.0,
            "CV_16S" => 100.0,
            "CV_32F" => 1.0 / 255.0,
            "CV_64F" => 1.0 / 255.0,
            _ => 1.0
        };
        using var chAdjusted = new Mat();
        if (channels == 1)
        {
            Cv2.CvtColor(bgr8, chAdjusted, ColorConversionCodes.BGR2GRAY);
        }
        else if (channels == 4)
        {
            Cv2.CvtColor(bgr8, chAdjusted, ColorConversionCodes.BGR2BGRA);
        }
        else
        {
            bgr8.CopyTo(chAdjusted);
        }

        var result = new Mat();
        chAdjusted.ConvertTo(result, MatType.MakeType(targetDepth, channels), scale);
        return result;
    }

    private static Operator CreateSingleImageOperator()
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("PatternType", "Chessboard", "string"));
        op.AddParameter(TestHelpers.CreateParameter("BoardWidth", "BoardWidth", "int", 9, 2, 30, true));
        op.AddParameter(TestHelpers.CreateParameter("BoardHeight", "BoardHeight", "int", 6, 2, 30, true));
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", "SquareSize", "double", 25.0, 0.1, 1000.0, true));
        op.AddParameter(TestHelpers.CreateParameter("Mode", "SingleImage", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "camera-calibration-asset", "string"));
        return op;
    }

    private static Operator CreateFolderCalibrationOperator(string folder, string outputPath)
    {
        var op = new Operator("Calib", OperatorType.CameraCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("PatternType", "Chessboard", "string"));
        op.AddParameter(TestHelpers.CreateParameter("BoardWidth", 9, "int"));
        op.AddParameter(TestHelpers.CreateParameter("BoardHeight", 6, "int"));
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", 25.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Mode", "FolderCalibration", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ImageFolder", folder, "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "camera-calibration-asset", "string"));
        // Legacy persisted flows may still contain this parameter; the operator must ignore it.
        op.AddParameter(TestHelpers.CreateParameter("CalibrationOutputPath", outputPath, "string"));
        return op;
    }

    private static ImageWrapper CreateChessboardImage(int boardWidth, int boardHeight, int squareSize)
    {
        var rows = boardHeight + 1;
        var cols = boardWidth + 1;
        var mat = new Mat(rows * squareSize, cols * squareSize, MatType.CV_8UC3, Scalar.White);

        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                if (((x + y) & 1) == 0)
                {
                    var rect = new Rect(x * squareSize, y * squareSize, squareSize, squareSize);
                    Cv2.Rectangle(mat, rect, Scalar.Black, -1);
                }
            }
        }

        Cv2.GaussianBlur(mat, mat, new Size(3, 3), 0);
        return new ImageWrapper(mat);
    }

    private static ImageWrapper CreateAsymmetricCircleGridImage(int cols, int rows, int stepPx, int radiusPx)
    {
        var margin = stepPx * 2;
        var width = margin * 2 + (cols * 2 - 1) * stepPx;
        var height = margin * 2 + (rows - 1) * stepPx;
        var mat = new Mat(height, width, MatType.CV_8UC3, Scalar.White);

        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var cx = margin + (2 * c + (r & 1)) * stepPx;
                var cy = margin + r * stepPx;
                Cv2.Circle(mat, new Point(cx, cy), radiusPx, Scalar.Black, -1, LineTypes.AntiAlias);
            }
        }

        return new ImageWrapper(mat);
    }

    private static void CreateSyntheticCalibrationDataset(
        string folder,
        int boardWidth,
        int boardHeight,
        double squareSizeMm)
    {
        const int imageWidth = 1280;
        const int imageHeight = 960;
        using var boardTemplate = CreateCanonicalBoard(boardWidth, boardHeight, squarePixels: 80);
        using var cameraMatrix = CreateCameraMatrix(920.0, 915.0, 646.0, 474.0);
        using var distCoeffs = new Mat(1, 5, MatType.CV_64FC1, Scalar.All(0));

        var poses = new (Vec3d Rotation, Vec3d Translation)[]
        {
            (new Vec3d(0.04, -0.08, 0.02), new Vec3d(-120, -70, 1220)),
            (new Vec3d(-0.05, 0.09, -0.03), new Vec3d(110, -40, 1260)),
            (new Vec3d(0.08, 0.03, 0.04), new Vec3d(-80, 65, 1180)),
            (new Vec3d(-0.07, -0.04, 0.05), new Vec3d(70, 90, 1320)),
            (new Vec3d(0.02, 0.12, -0.04), new Vec3d(-150, 30, 1360)),
            (new Vec3d(-0.09, 0.01, 0.02), new Vec3d(140, -95, 1280)),
            (new Vec3d(0.10, -0.03, -0.05), new Vec3d(-50, 110, 1240)),
            (new Vec3d(-0.02, -0.10, 0.06), new Vec3d(40, -120, 1340)),
            (new Vec3d(0.06, 0.06, 0.01), new Vec3d(-95, 85, 1200)),
            (new Vec3d(-0.08, 0.05, -0.02), new Vec3d(95, 20, 1300)),
            (new Vec3d(0.03, -0.12, 0.03), new Vec3d(-135, -25, 1380)),
            (new Vec3d(-0.04, 0.07, 0.05), new Vec3d(125, 70, 1230)),
            (new Vec3d(0.11, 0.01, -0.03), new Vec3d(-70, -100, 1270)),
            (new Vec3d(-0.06, -0.06, 0.04), new Vec3d(55, 105, 1330))
        };

        for (var i = 0; i < poses.Length; i++)
        {
            var path = Path.Combine(folder, $"view_{i + 1:000}.png");
            WriteProjectedBoard(
                path,
                boardTemplate,
                boardWidth,
                boardHeight,
                squareSizeMm,
                new Size(imageWidth, imageHeight),
                cameraMatrix,
                distCoeffs,
                poses[i].Rotation,
                poses[i].Translation);
        }
    }

    private static void WriteRollingShutterWarpedOutlierBoard(
        string path,
        int boardWidth,
        int boardHeight,
        double squareSizeMm,
        Vec3d rotation,
        Vec3d translation,
        float waveAmplitudePx)
    {
        const int imageWidth = 1280;
        const int imageHeight = 960;
        using var boardTemplate = CreateCanonicalBoard(boardWidth, boardHeight, squarePixels: 80);
        using var cameraMatrix = CreateCameraMatrix(920.0, 915.0, 646.0, 474.0);
        using var distCoeffs = new Mat(1, 5, MatType.CV_64FC1, Scalar.All(0));

        WriteProjectedBoard(
            path,
            boardTemplate,
            boardWidth,
            boardHeight,
            squareSizeMm,
            new Size(imageWidth, imageHeight),
            cameraMatrix,
            distCoeffs,
            rotation,
            translation);

        using var baseImg = Cv2.ImRead(path, ImreadModes.Grayscale);
        using var mapX = new Mat(imageHeight, imageWidth, MatType.CV_32FC1);
        using var mapY = new Mat(imageHeight, imageWidth, MatType.CV_32FC1);
        for (var y = 0; y < imageHeight; y++)
        {
            var dx = (float)(waveAmplitudePx * Math.Sin(y * 0.035));
            for (var x = 0; x < imageWidth; x++)
            {
                mapX.Set(y, x, x + dx);
                mapY.Set(y, x, (float)y);
            }
        }

        using var remapped = new Mat();
        Cv2.Remap(baseImg, remapped, mapX, mapY, InterpolationFlags.Linear, BorderTypes.Constant, new Scalar(180));
        Cv2.ImWrite(path, remapped);
    }

    private static Mat CreateCanonicalBoard(int boardWidth, int boardHeight, int squarePixels)
    {
        var cols = boardWidth + 1;
        var rows = boardHeight + 1;
        var board = new Mat(rows * squarePixels, cols * squarePixels, MatType.CV_8UC1, Scalar.White);
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                if (((x + y) & 1) == 0)
                {
                    Cv2.Rectangle(
                        board,
                        new Rect(x * squarePixels, y * squarePixels, squarePixels, squarePixels),
                        Scalar.Black,
                        -1);
                }
            }
        }

        Cv2.Rectangle(board, new Rect(0, 0, board.Cols - 1, board.Rows - 1), new Scalar(32), 3);
        return board;
    }

    private static void WriteProjectedBoard(
        string path,
        Mat boardTemplate,
        int boardWidth,
        int boardHeight,
        double squareSizeMm,
        Size imageSize,
        Mat cameraMatrix,
        Mat distCoeffs,
        Vec3d rotation,
        Vec3d translation)
    {
        var boardWidthMm = (boardWidth + 1) * squareSizeMm;
        var boardHeightMm = (boardHeight + 1) * squareSizeMm;
        var boardCorners = new[]
        {
            new Point3f(0, 0, 0),
            new Point3f((float)boardWidthMm, 0, 0),
            new Point3f((float)boardWidthMm, (float)boardHeightMm, 0),
            new Point3f(0, (float)boardHeightMm, 0)
        };

        using var rvec = new Mat(3, 1, MatType.CV_64FC1);
        rvec.Set(0, 0, rotation.Item0);
        rvec.Set(1, 0, rotation.Item1);
        rvec.Set(2, 0, rotation.Item2);
        using var tvec = new Mat(3, 1, MatType.CV_64FC1);
        tvec.Set(0, 0, translation.Item0);
        tvec.Set(1, 0, translation.Item1);
        tvec.Set(2, 0, translation.Item2);
        using var boardCornerMat = Mat.FromArray(boardCorners);
        using var projected = new Mat();
        using var jacobian = new Mat();
        Cv2.ProjectPoints(boardCornerMat, rvec, tvec, cameraMatrix, distCoeffs, projected, jacobian, 0.0);

        var destination = ReadPoint2fVector(projected);
        var source = new[]
        {
            new Point2f(0, 0),
            new Point2f(boardTemplate.Cols - 1, 0),
            new Point2f(boardTemplate.Cols - 1, boardTemplate.Rows - 1),
            new Point2f(0, boardTemplate.Rows - 1)
        };

        using var homography = Cv2.GetPerspectiveTransform(source, destination);
        using var canvas = new Mat(imageSize.Height, imageSize.Width, MatType.CV_8UC1, new Scalar(180));
        using var warped = new Mat();
        Cv2.WarpPerspective(boardTemplate, warped, homography, imageSize, InterpolationFlags.Linear, BorderTypes.Constant, new Scalar(180));
        using var blurred = new Mat();
        Cv2.GaussianBlur(warped, blurred, new Size(3, 3), 0.6);
        Cv2.ImWrite(path, blurred);
    }

    private static Mat CreateCameraMatrix(double fx, double fy, double cx, double cy)
    {
        var cameraMatrix = new Mat(3, 3, MatType.CV_64FC1, Scalar.All(0));
        cameraMatrix.Set(0, 0, fx);
        cameraMatrix.Set(1, 1, fy);
        cameraMatrix.Set(0, 2, cx);
        cameraMatrix.Set(1, 2, cy);
        cameraMatrix.Set(2, 2, 1.0);
        return cameraMatrix;
    }

    private static Point2f[] ReadPoint2fVector(Mat mat)
    {
        var count = Math.Max(mat.Rows, mat.Cols);
        var points = new Point2f[count];
        for (var i = 0; i < count; i++)
        {
            points[i] = mat.Rows >= mat.Cols ? mat.At<Point2f>(i, 0) : mat.At<Point2f>(0, i);
        }

        return points;
    }
}
