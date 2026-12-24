using System.IO;
using System.Linq;
using System.Reflection;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class StereoCalibrationOperatorTests
{
    private readonly StereoCalibrationOperator _operator;

    public StereoCalibrationOperatorTests()
    {
        _operator = new StereoCalibrationOperator(Substitute.For<ILogger<StereoCalibrationOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeStereoCalibration()
    {
        _operator.OperatorType.Should().Be(OperatorType.StereoCalibration);
    }

    [Fact]
    public async Task ExecuteAsync_WithNullInputs_ShouldReturnFailure()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        var result = await _operator.ExecuteAsync(op, null);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingRightImage_ShouldReturnFailure()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        using var leftImage = TestHelpers.CreateTestImage();
        var inputs = new Dictionary<string, object> { { "LeftImage", leftImage } };

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithValidImages_ShouldReturnSuccess()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        var legacyOutputPath = Path.Combine(Path.GetTempPath(), $"stereo-raw-output-{Guid.NewGuid():N}.json");
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "stereo-calibration-asset", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationOutputPath", legacyOutputPath, "string"));
        using var leftImage = CreateChessboardImage(9, 6, 40);
        using var rightImage = CreateChessboardImage(9, 6, 40);
        var inputs = new Dictionary<string, object>
        {
            { "LeftImage", leftImage },
            { "RightImage", rightImage }
        };

        var result = await _operator.ExecuteAsync(op, inputs);
        result.IsSuccess.Should().BeTrue();
        CalibrationAssetCandidateAssertions.ShouldMatchGovernedSavePayload(
            result.OutputData!,
            "stereo-calibration-asset");
        File.Exists(legacyOutputPath).Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_FolderCalibration_WithMismatchedStableKeys_ShouldFailClosed()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"stereo-calib-tests-{Guid.NewGuid():N}");
        var leftFolder = Path.Combine(tempRoot, "left");
        var rightFolder = Path.Combine(tempRoot, "right");
        Directory.CreateDirectory(leftFolder);
        Directory.CreateDirectory(rightFolder);

        try
        {
            WriteImage(Path.Combine(leftFolder, "part_001_left.png"));
            WriteImage(Path.Combine(leftFolder, "part_002_left.png"));
            WriteImage(Path.Combine(leftFolder, "part_003_left.png"));

            WriteImage(Path.Combine(rightFolder, "part_001_right.png"));
            WriteImage(Path.Combine(rightFolder, "part_003_right.png"));
            WriteImage(Path.Combine(rightFolder, "part_004_right.png"));

            var op = CreateFolderCalibrationOperator(leftFolder, rightFolder, Path.Combine(tempRoot, "stereo.json"), minValidPairs: 3);

            var result = await _operator.ExecuteAsync(op, null);

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().NotBeNull();
            result.ErrorMessage!.Should().Contain("mismatch");
            result.ErrorMessage.Should().Contain("part_002");
            result.ErrorMessage.Should().Contain("part_004");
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
    public void EvaluateStereoCalibrationQuality_WithPerViewOutlier_ShouldRejectAcceptance()
    {
        var method = typeof(StereoCalibrationOperator).GetMethod("EvaluateStereoCalibrationQuality", BindingFlags.NonPublic | BindingFlags.Static);
        method.Should().NotBeNull();

        var pairKeys = Enumerable.Range(1, 12)
            .Select(index => $"pair_{index:000}")
            .ToArray();

        var leftPerViewErrors = new double[] { 0.18, 0.21, 0.19, 0.22, 0.20, 0.17, 0.23, 0.18, 0.21, 0.20, 0.22, 0.91 };
        var rightPerViewErrors = new double[] { 0.17, 0.20, 0.18, 0.19, 0.21, 0.18, 0.20, 0.19, 0.18, 0.20, 0.21, 0.24 };

        var quality = method!.Invoke(null, new object[]
        {
            "Chessboard",
            new Size(9, 6),
            25.0,
            12,
            12,
            12,
            0.24,
            0.20,
            0.21,
            0.95,
            leftPerViewErrors,
            rightPerViewErrors,
            pairKeys,
            Array.Empty<string>()
        }) as CalibrationQualityV2;

        quality.Should().NotBeNull();
        quality!.Accepted.Should().BeFalse();
        quality.MaxError.Should().BeApproximately(0.91, 1e-6);
        quality.Diagnostics.Should().Contain(d => d.Contains("Quality gate failed", StringComparison.OrdinalIgnoreCase));
        quality.Diagnostics.Should().Contain(d => d.Contains("EpipolarError=0.9500", StringComparison.OrdinalIgnoreCase));
        quality.Diagnostics.Should().Contain(d => d.Contains("pair_012", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CalculateReprojectionStats_WithMismatchedIntrinsics_ShouldHonorProvidedCalibration()
    {
        var method = typeof(StereoCalibrationOperator).GetMethod("CalculateReprojectionStats", BindingFlags.NonPublic | BindingFlags.Instance);
        method.Should().NotBeNull();

        var objectPoints = CreateSyntheticObjectPointViews();
        using var actualCameraMatrix = CreateCameraMatrix(900, 880, 320, 240);
        using var actualDistCoeffs = new Mat(1, 5, MatType.CV_64FC1, Scalar.All(0));
        var imagePoints = ProjectSyntheticViews(objectPoints, actualCameraMatrix, actualDistCoeffs);

        using var mismatchedCameraMatrix = CreateCameraMatrix(220, 210, 40, 30);
        using var mismatchedDistCoeffs = new Mat(1, 5, MatType.CV_64FC1, Scalar.All(0));

        var stats = method!.Invoke(_operator, new object[] { objectPoints, imagePoints, mismatchedCameraMatrix, mismatchedDistCoeffs });
        stats.Should().NotBeNull();

        var meanError = Convert.ToDouble(stats!.GetType().GetProperty("MeanError")!.GetValue(stats));
        meanError.Should().BeGreaterThan(10.0);
    }

    [Fact]
    public void ValidateParameters_WithValidParams_ShouldBeValid()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("BoardWidth", 9));
        op.Parameters.Add(TestHelpers.CreateParameter("BoardHeight", 6));
        op.Parameters.Add(TestHelpers.CreateParameter("SquareSize", 25.0));
        op.Parameters.Add(TestHelpers.CreateParameter("MinValidPairs", 12));

        _operator.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ValidateParameters_WithInvalidMinValidPairs_ShouldBeInvalid()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("MinValidPairs", 2));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithInvalidBoardDimensions_ShouldBeInvalid()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("BoardWidth", 1));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Metadata_ShouldExposeVersion120ParameterRulesAndDependencies()
    {
        var type = typeof(StereoCalibrationOperator);
        var meta = type.GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.2.0");

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>().ToArray();
        rules.Select(r => r.Parameter).Should().Contain(new[] { "LeftImageFolder", "RightImageFolder", "MinValidPairs" });
        rules.Should().OnlyContain(r => r.ReasonCode == StereoCalibrationCore.FolderParamsRuleReasonCode);

        var contractAttr = type.GetCustomAttribute<OperatorImageContractProviderAttribute>();
        contractAttr.Should().NotBeNull();
        contractAttr!.ProviderType.Should().Be(typeof(StereoCalibrationImageContractProvider));

        var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>()
            .Select(d => d.DependencyType)
            .ToArray();
        deps.Should().Contain(typeof(StereoCalibrationCore));
        deps.Should().Contain(typeof(StereoCalibrationImageContractProvider));
        deps.Should().Contain(typeof(ImageContractVariantFactory));
        deps.Should().Contain(typeof(ImageInputRuntimeContractEvaluator));
    }

    [Theory]
    [InlineData("CV_16UC1")]
    [InlineData("CV_16SC3")]
    [InlineData("CV_32FC1")]
    [InlineData("CV_64FC3")]
    [InlineData("CV_64FC4")]
    public async Task ExecuteAsync_WithAdmittedNon8UMultiChannelInputs_ShouldDetectChessboard(string matTypeName)
    {
        var targetType = matTypeName switch
        {
            "CV_16UC1" => MatType.CV_16UC1,
            "CV_16SC3" => MatType.CV_16SC3,
            "CV_32FC1" => MatType.CV_32FC1,
            "CV_64FC3" => MatType.CV_64FC3,
            "CV_64FC4" => MatType.CV_64FC4,
            _ => throw new ArgumentOutOfRangeException(nameof(matTypeName))
        };

        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        using var leftImage = CreateChessboardImageAsType(9, 6, 40, targetType);
        using var rightImage = CreateChessboardImageAsType(9, 6, 40, targetType);
        leftImage.AddRef();
        rightImage.AddRef();

        var inputs = new Dictionary<string, object>
        {
            { "LeftImage", leftImage },
            { "RightImage", rightImage }
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();
        result.OutputData!["Found"].Should().Be(true);
    }

    [Fact]
    public async Task ExecuteAsync_WithNaNOnRightFloatImage_ShouldReject()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        using var leftImage = CreateChessboardImageAsType(9, 6, 40, MatType.CV_32FC1);
        using var rightImage = CreateChessboardImageAsType(9, 6, 40, MatType.CV_32FC1);
        rightImage.GetMat().Set(0, 0, float.NaN);
        leftImage.AddRef();
        rightImage.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "LeftImage", leftImage },
            { "RightImage", rightImage }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupportedDepthCv32S_ShouldReject()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        using var leftImage = new ImageWrapper(new Mat(64, 64, MatType.CV_32SC1, Scalar.All(0)));
        using var rightImage = new ImageWrapper(new Mat(64, 64, MatType.CV_32SC1, Scalar.All(0)));
        leftImage.AddRef();
        rightImage.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "LeftImage", leftImage },
            { "RightImage", rightImage }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_DEPTH_UNSUPPORTED");
    }

    [Fact]
    public async Task ExecuteAsync_WithUnsupported2ChannelImage_ShouldReject()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        using var leftImage = new ImageWrapper(new Mat(64, 64, MatType.CV_8UC2, Scalar.All(0)));
        using var rightImage = new ImageWrapper(new Mat(64, 64, MatType.CV_8UC2, Scalar.All(0)));
        leftImage.AddRef();
        rightImage.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "LeftImage", leftImage },
            { "RightImage", rightImage }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("IMAGE_CHANNELS_UNSUPPORTED");
    }

    [Fact]
    public async Task ExecuteAsync_WithMismatchedImageSizes_ShouldFail()
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        using var leftImage = new ImageWrapper(new Mat(64, 64, MatType.CV_8UC1, Scalar.All(0)));
        using var rightImage = new ImageWrapper(new Mat(64, 80, MatType.CV_8UC1, Scalar.All(0)));
        leftImage.AddRef();
        rightImage.AddRef();

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            { "LeftImage", leftImage },
            { "RightImage", rightImage }
        });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("same size");
    }

    private static ImageWrapper CreateChessboardImageAsType(int boardWidth, int boardHeight, int squareSize, MatType targetType)
    {
        using var baseWrapper = CreateChessboardImage(boardWidth, boardHeight, squareSize);
        var baseMat = baseWrapper.GetMat();
        var targetDepth = targetType.Depth;
        var targetChannels = targetType.Channels;

        using var channelSource = new Mat();
        if (targetChannels == 1)
        {
            Cv2.CvtColor(baseMat, channelSource, ColorConversionCodes.BGR2GRAY);
        }
        else if (targetChannels == 4)
        {
            Cv2.CvtColor(baseMat, channelSource, ColorConversionCodes.BGR2BGRA);
        }
        else
        {
            baseMat.CopyTo(channelSource);
        }

        var scale = targetDepth == MatType.CV_16U ? 257.0
            : targetDepth == MatType.CV_16S ? 100.0
            : (targetDepth == MatType.CV_32F || targetDepth == MatType.CV_64F) ? 1.0 / 255.0
            : 1.0;

        var converted = new Mat();
        channelSource.ConvertTo(converted, targetType, scale);
        return new ImageWrapper(converted);
    }

    private static Operator CreateFolderCalibrationOperator(string leftFolder, string rightFolder, string outputPath, int minValidPairs)
    {
        var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Mode", "FolderCalibration", "string"));
        op.AddParameter(TestHelpers.CreateParameter("LeftImageFolder", leftFolder, "string"));
        op.AddParameter(TestHelpers.CreateParameter("RightImageFolder", rightFolder, "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationOutputPath", outputPath, "string"));
        op.AddParameter(TestHelpers.CreateParameter("MinValidPairs", minValidPairs, "int"));
        return op;
    }

    private static void WriteImage(string path)
    {
        using var image = new Mat(16, 16, MatType.CV_8UC1, Scalar.Black);
        Cv2.ImWrite(path, image);
    }

    private static ImageWrapper CreateChessboardImage(int boardWidth, int boardHeight, int squareSize)
    {
        var rows = boardHeight + 1;
        var columns = boardWidth + 1;
        var image = new Mat(rows * squareSize, columns * squareSize, MatType.CV_8UC3, Scalar.White);

        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
        {
            if (((row + column) & 1) == 0)
            {
                Cv2.Rectangle(
                    image,
                    new Rect(column * squareSize, row * squareSize, squareSize, squareSize),
                    Scalar.Black,
                    -1);
            }
        }

        Cv2.GaussianBlur(image, image, new Size(3, 3), 0);
        return new ImageWrapper(image);
    }

    private static List<Point3f[]> CreateSyntheticObjectPointViews()
    {
        var points = new[]
        {
            new Point3f(0, 0, 0),
            new Point3f(40, 0, 5),
            new Point3f(0, 35, 10),
            new Point3f(35, 30, 0),
            new Point3f(15, 10, 25),
            new Point3f(45, 15, 30),
            new Point3f(10, 45, 20),
            new Point3f(38, 42, 15)
        };

        return new List<Point3f[]>
        {
            points.ToArray(),
            points.ToArray(),
            points.ToArray()
        };
    }

    private static List<Point2f[]> ProjectSyntheticViews(
        IReadOnlyList<Point3f[]> objectPoints,
        Mat cameraMatrix,
        Mat distCoeffs)
    {
        var rotations = new[]
        {
            new Vec3d(0.08, -0.04, 0.02),
            new Vec3d(-0.05, 0.06, 0.03),
            new Vec3d(0.04, 0.03, -0.07)
        };
        var translations = new[]
        {
            new Vec3d(-10, -5, 420),
            new Vec3d(15, 12, 470),
            new Vec3d(-20, 18, 520)
        };

        var projectedViews = new List<Point2f[]>(objectPoints.Count);
        for (var i = 0; i < objectPoints.Count; i++)
        {
            using var objectPointMat = Mat.FromArray(objectPoints[i]);
            using var rvec = new Mat(3, 1, MatType.CV_64FC1);
            rvec.Set(0, 0, rotations[i].Item0);
            rvec.Set(1, 0, rotations[i].Item1);
            rvec.Set(2, 0, rotations[i].Item2);
            using var tvec = new Mat(3, 1, MatType.CV_64FC1);
            tvec.Set(0, 0, translations[i].Item0);
            tvec.Set(1, 0, translations[i].Item1);
            tvec.Set(2, 0, translations[i].Item2);
            using var imagePointMat = new Mat();
            using var jacobian = new Mat();

            Cv2.ProjectPoints(objectPointMat, rvec, tvec, cameraMatrix, distCoeffs, imagePointMat, jacobian, 0.0);
            projectedViews.Add(ReadPoint2fVector(imagePointMat));
        }

        return projectedViews;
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
    public async Task ExecuteAsync_FolderCalibration_WithNonFiniteFloatTiffPairs_ShouldRejectWithContractCode()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"stereo_nan_folder_{Guid.NewGuid():N}");
        var leftDir = Path.Combine(tempRoot, "left");
        var rightDir = Path.Combine(tempRoot, "right");
        Directory.CreateDirectory(leftDir);
        Directory.CreateDirectory(rightDir);

        try
        {
            for (var i = 1; i <= 3; i++)
            {
                using var leftMat = new Mat(64, 64, MatType.CV_32FC1, new Scalar(0.5f));
                using var rightMat = new Mat(64, 64, MatType.CV_32FC1, new Scalar(0.5f));
                leftMat.Set(4, 4, float.NaN);

                Cv2.ImWrite(Path.Combine(leftDir, $"pair_{i:D2}_left.tiff"), leftMat).Should().BeTrue();
                Cv2.ImWrite(Path.Combine(rightDir, $"pair_{i:D2}_right.tiff"), rightMat).Should().BeTrue();
            }

            var op = new Operator("StereoCalibration", OperatorType.StereoCalibration, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Mode", "FolderCalibration", "enum"));
            op.AddParameter(TestHelpers.CreateParameter("LeftImageFolder", leftDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("RightImageFolder", rightDir, "string"));
            op.AddParameter(TestHelpers.CreateParameter("MinValidPairs", 3, "int"));

            var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("IMAGE_NONFINITE_INPUT");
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
    public void CalculateEpipolarError_WithStrongRadialDistortion_ShouldUndistortPointsBelowPointOnePixel()
    {
        using var k1 = CreateCameraMatrix(800.0, 800.0, 400.0, 300.0);
        using var k2 = CreateCameraMatrix(810.0, 805.0, 405.0, 295.0);
        using var d1 = CreateDistCoeffs(-0.25, 0.04, 0.001, -0.001, 0.0);
        using var d2 = CreateDistCoeffs(-0.25, 0.03, -0.001, 0.001, 0.0);
        using var zeroDist = CreateDistCoeffs(0.0, 0.0, 0.0, 0.0, 0.0);

        using var rvecStereo = CreateVec3dMat(0.02, -0.06, 0.01);
        using var tvecStereo = CreateVec3dMat(-120.0, 4.0, 10.0);
        using var rotation = new Mat();
        Cv2.Rodrigues(rvecStereo, rotation);
        using var fundamental = ComputeFundamentalMatrix(k1, k2, rotation, tvecStereo);

        var objectPointViews = CreateWideStereoObjectPointViews();
        using var zeroRvec = CreateVec3dMat(0.0, 0.0, 0.0);
        using var zeroTvec = CreateVec3dMat(0.0, 0.0, 0.0);

        var leftDistortedViews = new List<Point2f[]>(objectPointViews.Count);
        var rightDistortedViews = new List<Point2f[]>(objectPointViews.Count);
        foreach (var objectPoints in objectPointViews)
        {
            using var objMat = Mat.FromArray(objectPoints);
            using var leftProj = new Mat();
            using var rightProj = new Mat();
            using var jacLeft = new Mat();
            using var jacRight = new Mat();

            Cv2.ProjectPoints(objMat, zeroRvec, zeroTvec, k1, d1, leftProj, jacLeft, 0.0);
            Cv2.ProjectPoints(objMat, rvecStereo, tvecStereo, k2, d2, rightProj, jacRight, 0.0);

            leftDistortedViews.Add(ReadPoint2fVector(leftProj));
            rightDistortedViews.Add(ReadPoint2fVector(rightProj));
        }

        // 使用真实内参与 k1 = -0.25 强畸变系数去畸变后，双向对称极线误差必须远小于 0.1 px
        var undistortedEpipolarError = StereoCalibrationOperator.CalculateEpipolarError(
            leftDistortedViews,
            rightDistortedViews,
            k1,
            d1,
            k2,
            d2,
            fundamental);

        double.IsFinite(undistortedEpipolarError).Should().BeTrue();
        undistortedEpipolarError.Should().BeLessThan(0.1);

        // 对照验证：未去畸变（零畸变系数）时该强畸变场景极线误差必然显著大于 1.0 px（修复前必红）
        var rawDistortedEpipolarError = StereoCalibrationOperator.CalculateEpipolarError(
            leftDistortedViews,
            rightDistortedViews,
            k1,
            zeroDist,
            k2,
            zeroDist,
            fundamental);

        rawDistortedEpipolarError.Should().BeGreaterThan(1.0);
    }

    [Fact]
    public void CalculateEpipolarError_WithAsymmetricFocalLengthsAndDegenerateF_ShouldComputeSymmetricDistanceAndGuardZeroDenom()
    {
        // K1(fy=400), K2(fy=800), R=I, T=[-100, 0, 0]：
        // 右点相对左光心沿 Y 方向偏移 +2.0 px 时，d(p_r, F*p_l) = 2.0 px，d(p_l, F^T*p_r) = 1.0 px，
        // 双向对称极线距精确等于 (2.0 + 1.0) / 2.0 = 1.5 px（修复前单向距离返回 2.0 px）。
        using var k1 = CreateCameraMatrix(400.0, 400.0, 320.0, 240.0);
        using var k2 = CreateCameraMatrix(800.0, 800.0, 320.0, 240.0);
        using var zeroDist = CreateDistCoeffs(0.0, 0.0, 0.0, 0.0, 0.0);
        using var identity = Mat.Eye(3, 3, MatType.CV_64FC1).ToMat();
        using var translation = CreateVec3dMat(-100.0, 0.0, 0.0);
        using var fundamental = ComputeFundamentalMatrix(k1, k2, identity, translation);

        var leftViews = new List<Point2f[]> { new[] { new Point2f(320f, 240f) } };
        var rightViews = new List<Point2f[]> { new[] { new Point2f(320f, 242f) } };

        var symmetricError = StereoCalibrationOperator.CalculateEpipolarError(
            leftViews,
            rightViews,
            k1,
            zeroDist,
            k2,
            zeroDist,
            fundamental);

        symmetricError.Should().BeApproximately(1.5, 1e-6);

        // 退化基础矩阵（全零）必须安全返回 PositiveInfinity 而非 NaN
        using var degenerateF = new Mat(3, 3, MatType.CV_64FC1, Scalar.All(0));
        var degenerateError = StereoCalibrationOperator.CalculateEpipolarError(
            leftViews,
            rightViews,
            k1,
            zeroDist,
            k2,
            zeroDist,
            degenerateF);

        double.IsPositiveInfinity(degenerateError).Should().BeTrue();
    }

    private static Mat CreateDistCoeffs(double k1, double k2, double p1, double p2, double k3)
    {
        var dist = new Mat(1, 5, MatType.CV_64FC1, Scalar.All(0));
        dist.Set(0, 0, k1);
        dist.Set(0, 1, k2);
        dist.Set(0, 2, p1);
        dist.Set(0, 3, p2);
        dist.Set(0, 4, k3);
        return dist;
    }

    private static Mat CreateVec3dMat(double x, double y, double z)
    {
        var mat = new Mat(3, 1, MatType.CV_64FC1);
        mat.Set(0, 0, x);
        mat.Set(1, 0, y);
        mat.Set(2, 0, z);
        return mat;
    }

    private static Mat ComputeFundamentalMatrix(Mat k1, Mat k2, Mat rotation, Mat translation)
    {
        using var tSkew = new Mat(3, 3, MatType.CV_64FC1, Scalar.All(0));
        var tx = translation.At<double>(0, 0);
        var ty = translation.At<double>(1, 0);
        var tz = translation.At<double>(2, 0);
        tSkew.Set(0, 1, -tz);
        tSkew.Set(0, 2, ty);
        tSkew.Set(1, 0, tz);
        tSkew.Set(1, 2, -tx);
        tSkew.Set(2, 0, -ty);
        tSkew.Set(2, 1, tx);

        using var k1Inv = new Mat();
        using var k2Inv = new Mat();
        using var k2InvT = new Mat();
        Cv2.Invert(k1, k1Inv);
        Cv2.Invert(k2, k2Inv);
        Cv2.Transpose(k2Inv, k2InvT);

        using var essential = Multiply3x3(tSkew, rotation);
        using var k2InvTEssential = Multiply3x3(k2InvT, essential);
        return Multiply3x3(k2InvTEssential, k1Inv);
    }

    private static Mat Multiply3x3(Mat a, Mat b)
    {
        var result = new Mat(3, 3, MatType.CV_64FC1, Scalar.All(0));
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                var sum = 0.0;
                for (var k = 0; k < 3; k++)
                {
                    sum += a.At<double>(r, k) * b.At<double>(k, c);
                }

                result.Set(r, c, sum);
            }
        }

        return result;
    }

    private static List<Point3f[]> CreateWideStereoObjectPointViews()
    {
        var depths = new[] { 460f, 540f, 620f };
        var views = new List<Point3f[]>(depths.Length);
        foreach (var baseZ in depths)
        {
            var points = new List<Point3f>(35);
            for (var row = -2; row <= 2; row++)
            {
                for (var col = -3; col <= 3; col++)
                {
                    var x = col * 60f;
                    var y = row * 60f;
                    var z = baseZ + col * 5f - row * 4f;
                    points.Add(new Point3f(x, y, z));
                }
            }

            views.Add(points.ToArray());
        }

        return views;
    }
}
