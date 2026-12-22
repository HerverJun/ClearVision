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
public class FisheyeCalibrationOperatorTests
{
    private readonly FisheyeCalibrationOperator _operator;

    public FisheyeCalibrationOperatorTests()
    {
        _operator = new FisheyeCalibrationOperator(Substitute.For<ILogger<FisheyeCalibrationOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeFisheyeCalibration()
    {
        _operator.OperatorType.Should().Be(OperatorType.FisheyeCalibration);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("PatternType", "InvalidBoard")]
    [InlineData("Mode", "UnknownMode")]
    [InlineData("DetectorMode", "UnknownDetector")]
    [InlineData("OutlierRejectionMode", "RansacMagic")]
    public async Task ExecuteAsync_WithInvalidEnumOption_ShouldFailParameterValidationBeforeExecution(
        string paramName,
        string invalidValue)
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(paramName, invalidValue, "string"));

        var result = await _operator.ExecuteAsync(op, null);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(paramName);
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImage_ShouldReturnSuccess()
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        var legacyOutputPath = Path.Combine(Path.GetTempPath(), $"fisheye-raw-output-{Guid.NewGuid():N}.json");
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "fisheye-calibration-asset", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationOutputPath", legacyOutputPath, "string"));
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        // 没有标定板的图像会返回成功但 Found=false
        result.IsSuccess.Should().BeTrue();
        result.OutputData.Should().ContainKey("DetectorUsed");
        CalibrationAssetCandidateAssertions.ShouldMatchGovernedSavePayload(
            result.OutputData!,
            "fisheye-calibration-asset");
        File.Exists(legacyOutputPath).Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithCalibrationParams_ShouldContainExpectedOutputs()
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        using var image = TestHelpers.CreateTestImage();
        var inputs = TestHelpers.CreateImageInputs(image);

        var result = await _operator.ExecuteAsync(op, inputs);
        result.OutputData.Should().ContainKey("Image");
    }

    [Fact]
    public async Task ExecuteAsync_SingleImage_Chessboard_ShouldDetectAndOutputPreviewBundle()
    {
        var op = CreateSingleImageOperator();
        using var chessboard = CreateChessboardImage(9, 6, 40);

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(chessboard));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Found"].Should().Be(true);
        Convert.ToInt32(result.OutputData["CornerCount"]).Should().Be(54);
        result.OutputData["DetectorUsed"].ToString().Should().NotBeNullOrWhiteSpace().And.NotBe("None");

        var calibrationJson = result.OutputData["CalibrationData"].ToString();
        calibrationJson.Should().NotBeNullOrWhiteSpace();
        using var doc = JsonDocument.Parse(calibrationJson!);
        doc.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(2);
        doc.RootElement.GetProperty("transformModel").GetString().Should().Be("preview");
        doc.RootElement.GetProperty("quality").GetProperty("accepted").GetBoolean().Should().BeFalse();
        CalibrationAssetCandidateAssertions.ShouldMatchGovernedSavePayload(
            result.OutputData!,
            "fisheye-calibration-asset");
    }

    [Fact]
    public async Task ExecuteAsync_SingleImage_GrayscaleInput_ShouldProduce3ChannelPreviewImage()
    {
        var op = CreateSingleImageOperator();
        using var colorBoard = CreateChessboardImage(9, 6, 40);
        using var grayMat = new Mat();
        Cv2.CvtColor(colorBoard.GetMat(), grayMat, ColorConversionCodes.BGR2GRAY);
        using var grayWrapper = new ImageWrapper(grayMat.Clone());

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(grayWrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Found"].Should().Be(true);
        var outImage = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImage.GetMat().Channels().Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_SingleImage_AsymmetricCircleGrid_ShouldDetectPattern()
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("PatternType", "AsymmetricCircleGrid", "string"));
        op.AddParameter(TestHelpers.CreateParameter("BoardWidth", 4, "int"));
        op.AddParameter(TestHelpers.CreateParameter("BoardHeight", 11, "int"));
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", 20.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Mode", "SingleImage", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "fisheye-calibration-asset", "string"));

        using var circleBoard = CreateAsymmetricCircleGridImage(cols: 4, rows: 11, stepPx: 36, radiusPx: 11);
        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(circleBoard));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Found"].Should().Be(true);
        Convert.ToInt32(result.OutputData["CornerCount"]).Should().Be(44);
        result.OutputData["DetectorUsed"].Should().Be("AsymmetricCircleGrid");
    }

    [Fact]
    public async Task ExecuteAsync_FolderCalibration_WithSyntheticDataset_ShouldProduceAcceptedKannalaBrandtBundle()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"fisheye-calib-{Guid.NewGuid():N}");
        var imageFolder = Path.Combine(tempRoot, "images");
        var outputPath = Path.Combine(tempRoot, "fisheye_bundle.json");
        Directory.CreateDirectory(imageFolder);

        try
        {
            CreateSyntheticCalibrationDataset(imageFolder, boardWidth: 9, boardHeight: 6, squareSizeMm: 25.0);
            var op = CreateFolderCalibrationOperator(imageFolder, outputPath);

            var result = await _operator.ExecuteAsync(op, null);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData.Should().NotBeNull();
            result.OutputData!["Accepted"].Should().Be(true);
            Convert.ToDouble(result.OutputData["CalibrationError"]).Should().BeLessThanOrEqualTo(0.35);
            Convert.ToDouble(result.OutputData["ReprojectionError"]).Should().BeLessThanOrEqualTo(0.35);
            Convert.ToDouble(result.OutputData["MaxReprojectionError"]).Should().BeLessThanOrEqualTo(0.60);
            Convert.ToInt32(result.OutputData["ImageCount"]).Should().BeGreaterOrEqualTo(12);
            Assert.IsType<double[]>(result.OutputData["PerViewErrors"]).Length.Should().BeGreaterOrEqualTo(12);
            result.OutputData.Should().ContainKey("CoverageRatio");
            result.OutputData.Should().ContainKey("CornersCovered");
            result.OutputData.Should().ContainKey("MaxTiltDeg");
            result.OutputData.Should().ContainKey("MeanTiltDeg");
            result.OutputData.Should().ContainKey("HealthPassed");
            result.OutputData.Should().ContainKey("DetectorUsed");
            File.Exists(outputPath).Should().BeFalse("calibration operators must not persist raw client paths");
            CalibrationAssetCandidateAssertions.ShouldMatchGovernedSavePayload(
                result.OutputData!,
                "fisheye-calibration-asset");

            var calibrationJson = result.OutputData["CalibrationData"].ToString()!;
            using var doc = JsonDocument.Parse(calibrationJson);
            doc.RootElement.GetProperty("quality").GetProperty("accepted").GetBoolean().Should().BeTrue();
            doc.RootElement.GetProperty("distortion").GetProperty("coefficients").GetArrayLength().Should().Be(4);

            var loaded = IntrinsicsCalibrationRuntimeFactory.TryCreate(
                calibrationJson,
                CalibrationKindV2.FisheyeIntrinsics,
                new[] { DistortionModelV2.KannalaBrandt },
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
    public async Task ExecuteAsync_FolderCalibration_WithWideAngleBarrelDistortedFisheyeDataset_ShouldRecoverTrueFocalLength()
    {
        // Regression for P1 defect: hardcoded UseIntrinsicGuess (0.8 * W = 512 px) crashed OpenCV CalibrateExtrinsics/InitExtrinsics
        // on real wide-angle Kannala-Brandt fisheye lenses where true focal length is ~0.39 * W (250 px on 640x480).
        var tempRoot = Path.Combine(Path.GetTempPath(), $"fisheye-calib-wide-{Guid.NewGuid():N}");
        var imageFolder = Path.Combine(tempRoot, "images");
        Directory.CreateDirectory(imageFolder);

        try
        {
            CreateWideAngleBarrelDistortedFisheyeDataset(imageFolder, boardWidth: 9, boardHeight: 6, squareSizeMm: 25.0);
            var op = CreateFolderCalibrationOperator(imageFolder, Path.Combine(tempRoot, "ignored_wide.json"));

            var result = await _operator.ExecuteAsync(op, null);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["Accepted"].Should().Be(true);
            Convert.ToDouble(result.OutputData["ReprojectionError"]).Should().BeLessThanOrEqualTo(0.35);

            var calibrationJson = result.OutputData["CalibrationData"].ToString()!;
            using var doc = JsonDocument.Parse(calibrationJson);
            var cameraMatrix = doc.RootElement.GetProperty("intrinsics").GetProperty("cameraMatrix");
            var fx = cameraMatrix[0][0].GetDouble();
            var fy = cameraMatrix[1][1].GetDouble();
            fx.Should().BeApproximately(250.0, 12.0);
            fy.Should().BeApproximately(249.0, 12.0);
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
    public async Task ExecuteAsync_FolderCalibration_WithMultiTierWarpedOutliers_IterativeMadShouldRejectAllOutliers()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"fisheye-calib-mad-{Guid.NewGuid():N}");
        var imageFolder = Path.Combine(tempRoot, "images");
        Directory.CreateDirectory(imageFolder);

        try
        {
            CreateSyntheticCalibrationDataset(imageFolder, boardWidth: 9, boardHeight: 6, squareSizeMm: 25.0);
            WriteRollingShutterWarpedOutlierBoard(
                Path.Combine(imageFolder, "view_015_outlier_severe.png"),
                boardWidth: 9,
                boardHeight: 6,
                squareSizeMm: 25.0,
                rotation: new Vec3d(0.15, -0.15, 0.03),
                translation: new Vec3d(-120, -80, 740),
                waveAmplitudePx: 7.5f);
            WriteRollingShutterWarpedOutlierBoard(
                Path.Combine(imageFolder, "view_016_outlier_masked.png"),
                boardWidth: 9,
                boardHeight: 6,
                squareSizeMm: 25.0,
                rotation: new Vec3d(-0.16, 0.14, -0.04),
                translation: new Vec3d(-60, -40, 760),
                waveAmplitudePx: 2.0f);

            var madOp = CreateFolderCalibrationOperator(imageFolder, Path.Combine(tempRoot, "ignored_mad.json"));
            madOp.AddParameter(TestHelpers.CreateParameter("OutlierRejectionMode", "IterativeMad", "string"));

            var madResult = await _operator.ExecuteAsync(madOp, null);

            madResult.IsSuccess.Should().BeTrue(madResult.ErrorMessage);
            Convert.ToInt32(madResult.OutputData!["RejectedOutlierCount"]).Should().BeGreaterOrEqualTo(2);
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
        var tempRoot = Path.Combine(Path.GetTempPath(), $"fisheye-calib-health-{Guid.NewGuid():N}");
        var imageFolder = Path.Combine(tempRoot, "images");
        Directory.CreateDirectory(imageFolder);

        try
        {
            CreateSyntheticCalibrationDataset(imageFolder, boardWidth: 9, boardHeight: 6, squareSizeMm: 25.0);
            var op = CreateFolderCalibrationOperator(imageFolder, Path.Combine(tempRoot, "ignored.json"));
            op.AddParameter(TestHelpers.CreateParameter("EnableHealthGate", true, "bool"));

            var result = await _operator.ExecuteAsync(op, null);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["Accepted"].Should().Be(false);
            result.OutputData["HealthPassed"].Should().Be(false);
            Convert.ToDouble(result.OutputData["CalibrationError"]).Should().BeLessThanOrEqualTo(0.35);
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
    public void ValidateParameters_WithValidBoardSize_ShouldBeValid()
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("BoardWidth", 9));
        op.Parameters.Add(TestHelpers.CreateParameter("BoardHeight", 6));
        op.Parameters.Add(TestHelpers.CreateParameter("SquareSize", 25.0));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidBoardWidth_ShouldBeInvalid()
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("BoardWidth", 1));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithInvalidSquareSize_ShouldBeInvalid()
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("SquareSize", 0.0));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("not-a-number")]
    public void ValidateParameters_WithStringifiedNonFiniteSquareSize_ShouldBeInvalid(string nonFiniteText)
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", nonFiniteText, "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void OperatorMeta_Version_ShouldBe130_AndImageContractShouldHave28Variants()
    {
        var meta = typeof(FisheyeCalibrationOperator)
            .GetCustomAttributes(typeof(ClearVision.Product.Core.Attributes.OperatorMetaAttribute), false)
            .Cast<ClearVision.Product.Core.Attributes.OperatorMetaAttribute>()
            .Single();
        meta.Version.Should().Be("1.3.0");

        var contracts = ClearVision.Product.Core.Services.OperatorImageContractResolver.Resolve(
            typeof(FisheyeCalibrationOperator),
            OperatorType.FisheyeCalibration);
        contracts.Should().HaveCount(1);
        contracts[0].Variants.Should().HaveCount(28);
        contracts[0].Variants.Should().NotContain(v => v.Admission == ClearVision.Product.Core.Services.ImageContractAdmission.Unknown);
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseVariantImagePort_ShouldNormalizeAndSucceed()
    {
        var op = CreateSingleImageOperator();
        using var chessboard = CreateChessboardImage(9, 6, 40);
        chessboard.AddRef();
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["image"] = chessboard
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Found"].Should().Be(true);
        inputs.Should().ContainKey("Image");
        inputs.Should().NotContainKey("image");
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseImagePorts_ShouldFail()
    {
        var op = CreateSingleImageOperator();
        using var img1 = CreateChessboardImage(9, 6, 40);
        using var img2 = CreateChessboardImage(9, 6, 40);
        img1.AddRef();
        img2.AddRef();
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Image"] = img1,
            ["image"] = img2
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Image");
    }

    [Theory]
    [InlineData("CV_16UC1", 1, 257.0)]
    [InlineData("CV_16UC3", 3, 257.0)]
    [InlineData("CV_16SC1", 1, 100.0)]
    [InlineData("CV_16SC3", 3, 100.0)]
    [InlineData("CV_16SC4", 4, 100.0)]
    [InlineData("CV_32FC1", 1, 1.0 / 255.0)]
    [InlineData("CV_32FC3", 3, 1.0 / 255.0)]
    [InlineData("CV_64FC1", 1, 1.0 / 255.0)]
    [InlineData("CV_64FC3", 3, 1.0 / 255.0)]
    [InlineData("CV_64FC4", 4, 1.0 / 255.0)]
    public async Task ExecuteAsync_SingleImage_WithAdmittedDepthAndChannels_ShouldDetectChessboard(
        string matTypeName,
        int channels,
        double scale)
    {
        var op = CreateSingleImageOperator();
        using var baseBoard = CreateChessboardImage(9, 6, 40);
        using var converted = new Mat();
        using var sourceMat = channels switch
        {
            1 => ConvertToSingleChannel(baseBoard.GetMat()),
            4 => ConvertToBgra(baseBoard.GetMat()),
            _ => baseBoard.GetMat().Clone()
        };
        sourceMat.ConvertTo(converted, ParseMatType(matTypeName), scale);
        using var wrapper = new ImageWrapper(converted.Clone());
        wrapper.AddRef();

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Found"].Should().Be(true);
        Convert.ToInt32(result.OutputData["CornerCount"]).Should().Be(54);
        var outImage = result.OutputData["Image"].Should().BeOfType<ImageWrapper>().Subject;
        outImage.GetMat().Type().Should().Be(MatType.CV_8UC3);
    }

    [Theory]
    [InlineData("CV_32FC1", float.NaN)]
    [InlineData("CV_32FC3", float.PositiveInfinity)]
    [InlineData("CV_64FC1", double.NaN)]
    [InlineData("CV_64FC3", double.NegativeInfinity)]
    public async Task ExecuteAsync_SingleImage_WithNonFiniteFloatInput_ShouldFailContract(
        string matTypeName,
        double badValue)
    {
        var op = CreateSingleImageOperator();
        var mt = ParseMatType(matTypeName);
        using var mat = new Mat(120, 120, mt, Scalar.All(0.5));
        if (mt.Depth == MatType.CV_32F)
        {
            if (mt.Channels == 1)
                mat.Set(10, 10, (float)badValue);
            else
                mat.Set(10, 10, new Vec3f((float)badValue, 0.5f, 0.5f));
        }
        else
        {
            if (mt.Channels == 1)
                mat.Set(10, 10, badValue);
            else
                mat.Set(10, 10, new Vec3d(badValue, 0.5, 0.5));
        }

        using var wrapper = new ImageWrapper(mat.Clone());
        wrapper.AddRef();

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Theory]
    [InlineData("CV_8SC1", "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_32SC1", "IMAGE_DEPTH_UNSUPPORTED")]
    [InlineData("CV_8UC2", "IMAGE_CHANNELS_UNSUPPORTED")]
    [InlineData("CV_32FC2", "IMAGE_CHANNELS_UNSUPPORTED")]
    public async Task ExecuteAsync_SingleImage_WithUnsupportedDepthOrChannels_ShouldFailContract(
        string matTypeName,
        string expectedFailureCode)
    {
        var op = CreateSingleImageOperator();
        using var mat = new Mat(64, 64, ParseMatType(matTypeName), Scalar.All(0));
        using var wrapper = new ImageWrapper(mat.Clone());
        wrapper.AddRef();

        var result = await _operator.ExecuteAsync(op, TestHelpers.CreateImageInputs(wrapper));

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(expectedFailureCode);
    }

    private static MatType ParseMatType(string matTypeName) => matTypeName switch
    {
        "CV_8SC1" => MatType.CV_8SC1,
        "CV_8UC2" => MatType.CV_8UC2,
        "CV_16UC1" => MatType.CV_16UC1,
        "CV_16UC3" => MatType.CV_16UC3,
        "CV_16SC1" => MatType.CV_16SC1,
        "CV_16SC3" => MatType.CV_16SC3,
        "CV_16SC4" => MatType.CV_16SC4,
        "CV_32SC1" => MatType.CV_32SC1,
        "CV_32FC1" => MatType.CV_32FC1,
        "CV_32FC2" => MatType.CV_32FC2,
        "CV_32FC3" => MatType.CV_32FC3,
        "CV_64FC1" => MatType.CV_64FC1,
        "CV_64FC3" => MatType.CV_64FC3,
        "CV_64FC4" => MatType.CV_64FC4,
        _ => throw new ArgumentOutOfRangeException(nameof(matTypeName), matTypeName, "Unsupported test MatType.")
    };

    private static Mat ConvertToSingleChannel(Mat bgr)
    {
        var gray = new Mat();
        Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
        return gray;
    }

    private static Mat ConvertToBgra(Mat bgr)
    {
        var bgra = new Mat();
        Cv2.CvtColor(bgr, bgra, ColorConversionCodes.BGR2BGRA);
        return bgra;
    }

    private static Operator CreateSingleImageOperator()
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("PatternType", "Chessboard", "string"));
        op.AddParameter(TestHelpers.CreateParameter("BoardWidth", 9, "int"));
        op.AddParameter(TestHelpers.CreateParameter("BoardHeight", 6, "int"));
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", 25.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Mode", "SingleImage", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "fisheye-calibration-asset", "string"));
        return op;
    }

    private static Operator CreateFolderCalibrationOperator(string folder, string outputPath)
    {
        var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("PatternType", "Chessboard", "string"));
        op.AddParameter(TestHelpers.CreateParameter("BoardWidth", 9, "int"));
        op.AddParameter(TestHelpers.CreateParameter("BoardHeight", 6, "int"));
        op.AddParameter(TestHelpers.CreateParameter("SquareSize", 25.0, "double"));
        op.AddParameter(TestHelpers.CreateParameter("Mode", "FolderCalibration", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ImageFolder", folder, "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "fisheye-calibration-asset", "string"));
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

    private static void CreateWideAngleBarrelDistortedFisheyeDataset(
        string folder,
        int boardWidth,
        int boardHeight,
        double squareSizeMm)
    {
        const int imageWidth = 640;
        const int imageHeight = 480;
        const int squarePixels = 50;
        using var boardTemplate = CreateCanonicalBoard(boardWidth, boardHeight, squarePixels);
        using var cameraMatrix = CreateCameraMatrix(250.0, 249.0, 320.0, 240.0);
        using var distCoeffs = new Mat(4, 1, MatType.CV_64FC1);
        distCoeffs.Set(0, 0, -0.055);
        distCoeffs.Set(1, 0, 0.012);
        distCoeffs.Set(2, 0, -0.002);
        distCoeffs.Set(3, 0, 0.0003);

        var pixelGrid = new Point2f[imageWidth * imageHeight];
        var idx = 0;
        for (var y = 0; y < imageHeight; y++)
        {
            for (var x = 0; x < imageWidth; x++)
            {
                pixelGrid[idx++] = new Point2f(x, y);
            }
        }

        using var distortedPixels = Mat.FromArray(pixelGrid);
        using var undistortedMat = new Mat();
        Cv2.FishEye.UndistortPoints(distortedPixels, undistortedMat, cameraMatrix, distCoeffs);
        var normalizedRays = ReadPoint2fVector(undistortedMat);

        var poses = new (Vec3d Rotation, Vec3d Translation)[]
        {
            (new Vec3d(0.16, -0.18, 0.04), new Vec3d(-110, -75, 290)),
            (new Vec3d(-0.18, 0.20, -0.05), new Vec3d(-70, -70, 300)),
            (new Vec3d(0.22, 0.10, 0.06), new Vec3d(-105, -35, 285)),
            (new Vec3d(-0.20, -0.14, 0.08), new Vec3d(-75, -30, 310)),
            (new Vec3d(0.10, 0.24, -0.06), new Vec3d(-120, -50, 315)),
            (new Vec3d(-0.22, 0.08, 0.04), new Vec3d(-60, -80, 295)),
            (new Vec3d(0.24, -0.10, -0.08), new Vec3d(-90, -25, 285)),
            (new Vec3d(-0.12, -0.22, 0.10), new Vec3d(-80, -85, 305)),
            (new Vec3d(0.18, 0.18, 0.03), new Vec3d(-110, -30, 285)),
            (new Vec3d(-0.20, 0.14, -0.05), new Vec3d(-70, -55, 300)),
            (new Vec3d(0.14, -0.24, 0.05), new Vec3d(-115, -65, 315)),
            (new Vec3d(-0.15, 0.19, 0.07), new Vec3d(-65, -40, 290)),
            (new Vec3d(0.21, 0.05, -0.06), new Vec3d(-95, -78, 295)),
            (new Vec3d(-0.16, -0.18, 0.07), new Vec3d(-78, -28, 305))
        };

        for (var i = 0; i < poses.Length; i++)
        {
            using var rvec = new Mat(3, 1, MatType.CV_64FC1);
            rvec.Set(0, 0, poses[i].Rotation.Item0);
            rvec.Set(1, 0, poses[i].Rotation.Item1);
            rvec.Set(2, 0, poses[i].Rotation.Item2);
            using var rmat = new Mat();
            Cv2.Rodrigues(rvec, rmat);

            using var hB2C = new Mat(3, 3, MatType.CV_64FC1);
            for (var r = 0; r < 3; r++)
            {
                hB2C.Set(r, 0, rmat.At<double>(r, 0));
                hB2C.Set(r, 1, rmat.At<double>(r, 1));
            }

            hB2C.Set(0, 2, poses[i].Translation.Item0);
            hB2C.Set(1, 2, poses[i].Translation.Item1);
            hB2C.Set(2, 2, poses[i].Translation.Item2);

            using var hC2B = new Mat();
            Cv2.Invert(hB2C, hC2B);
            var h00 = hC2B.At<double>(0, 0);
            var h01 = hC2B.At<double>(0, 1);
            var h02 = hC2B.At<double>(0, 2);
            var h10 = hC2B.At<double>(1, 0);
            var h11 = hC2B.At<double>(1, 1);
            var h12 = hC2B.At<double>(1, 2);
            var h20 = hC2B.At<double>(2, 0);
            var h21 = hC2B.At<double>(2, 1);
            var h22 = hC2B.At<double>(2, 2);

            using var mapX = new Mat(imageHeight, imageWidth, MatType.CV_32FC1);
            using var mapY = new Mat(imageHeight, imageWidth, MatType.CV_32FC1);
            var rayIndex = 0;
            for (var y = 0; y < imageHeight; y++)
            {
                for (var x = 0; x < imageWidth; x++)
                {
                    var ray = normalizedRays[rayIndex++];
                    var w = (h20 * ray.X) + (h21 * ray.Y) + h22;
                    if (w > 1e-6)
                    {
                        var xMm = ((h00 * ray.X) + (h01 * ray.Y) + h02) / w;
                        var yMm = ((h10 * ray.X) + (h11 * ray.Y) + h12) / w;
                        mapX.Set(y, x, (float)(((xMm / squareSizeMm) + 1.0) * squarePixels));
                        mapY.Set(y, x, (float)(((yMm / squareSizeMm) + 1.0) * squarePixels));
                    }
                    else
                    {
                        mapX.Set(y, x, -10f);
                        mapY.Set(y, x, -10f);
                    }
                }
            }

            using var remapped = new Mat();
            Cv2.Remap(boardTemplate, remapped, mapX, mapY, InterpolationFlags.Linear, BorderTypes.Constant, new Scalar(180));
            using var blurred = new Mat();
            Cv2.GaussianBlur(remapped, blurred, new Size(3, 3), 0.5);
            Cv2.ImWrite(Path.Combine(folder, $"fisheye_wide_{i + 1:000}.png"), blurred);
        }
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
            (new Vec3d(0.18, -0.22, 0.05), new Vec3d(-180, -130, 720)),
            (new Vec3d(-0.20, 0.24, -0.06), new Vec3d(-40, -120, 750)),
            (new Vec3d(0.25, 0.12, 0.08), new Vec3d(-160, -20, 700)),
            (new Vec3d(-0.22, -0.15, 0.10), new Vec3d(-60, -10, 780)),
            (new Vec3d(0.10, 0.28, -0.08), new Vec3d(-200, -50, 790)),
            (new Vec3d(-0.26, 0.08, 0.04), new Vec3d(-20, -140, 740)),
            (new Vec3d(0.28, -0.10, -0.10), new Vec3d(-120, 10, 710)),
            (new Vec3d(-0.12, -0.26, 0.12), new Vec3d(-80, -150, 770)),
            (new Vec3d(0.20, 0.20, 0.03), new Vec3d(-170, -10, 700)),
            (new Vec3d(-0.24, 0.16, -0.05), new Vec3d(-50, -60, 760)),
            (new Vec3d(0.14, -0.28, 0.06), new Vec3d(-190, -80, 800)),
            (new Vec3d(-0.16, 0.22, 0.09), new Vec3d(-30, -30, 720)),
            (new Vec3d(0.26, 0.06, -0.07), new Vec3d(-140, -135, 740)),
            (new Vec3d(-0.18, -0.20, 0.08), new Vec3d(-70, 5, 770))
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

    [Fact]
    public async Task ExecuteAsync_FolderCalibration_WithAlphaChannelNaNFloat4Tiff_ShouldRejectAllNonFiniteSamples()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"fisheye_alpha_nan_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            using var boardWrapper = CreateChessboardImage(9, 6, 32);
            using var bgr32 = new Mat();
            boardWrapper.GetMat().ConvertTo(bgr32, MatType.CV_32FC3, 1.0 / 255.0);
            using var alpha32 = new Mat(bgr32.Rows, bgr32.Cols, MatType.CV_32FC1, new Scalar(1.0f));
            alpha32.Set(2, 2, float.NaN);

            Mat[] bgrChannels = Cv2.Split(bgr32);
            using var bgra32 = new Mat();
            try
            {
                Cv2.Merge([bgrChannels[0], bgrChannels[1], bgrChannels[2], alpha32], bgra32);
            }
            finally
            {
                foreach (var ch in bgrChannels)
                {
                    ch.Dispose();
                }
            }

            for (var i = 1; i <= 12; i++)
            {
                Cv2.ImWrite(Path.Combine(tempRoot, $"board_{i:D2}.tiff"), bgra32).Should().BeTrue();
            }

            var op = new Operator("FisheyeCalibration", OperatorType.FisheyeCalibration, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Mode", "FolderCalibration", "enum"));
            op.AddParameter(TestHelpers.CreateParameter("ImageFolder", tempRoot, "string"));
            op.AddParameter(TestHelpers.CreateParameter("BoardWidth", 9, "int"));
            op.AddParameter(TestHelpers.CreateParameter("BoardHeight", 6, "int"));

            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());

            result.IsSuccess.Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
