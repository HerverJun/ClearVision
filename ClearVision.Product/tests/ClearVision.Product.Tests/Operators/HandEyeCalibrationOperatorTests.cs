using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class HandEyeCalibrationOperatorTests
{
    [Fact]
    public async Task ExecuteAsync_WithSyntheticEyeInHandSamples_ShouldRecoverHandEyeTransform()
    {
        var sut = new HandEyeCalibrationOperator(Substitute.For<ILogger<HandEyeCalibrationOperator>>());
        var op = CreateCalibrationOperator("eye_in_hand");
        var (robotPoses, boardPoses, expectedCameraToTool) = CreateSyntheticEyeInHandDataset();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var estimated = ExtractHandEyeTransform(result);

        TranslationError(estimated, expectedCameraToTool).Should().BeLessThan(0.005);
        RotationErrorDegrees(estimated, expectedCameraToTool).Should().BeLessThan(0.5);
        var outputData = result.OutputData!;
        outputData["CalibrationQuality"].Should().Be("good");
        outputData["HtmlReport"].Should().BeOfType<string>().Which.Should().Contain("Hand-Eye Calibration Validation Report");
        CalibrationAssetCandidateAssertions.ShouldMatchGovernedSavePayload(
            outputData,
            "hand-eye-calibration-asset");
    }

    [Fact]
    public async Task ExecuteAsync_WithSyntheticEyeToHandSamples_ShouldRecoverCameraToBaseTransform()
    {
        var sut = new HandEyeCalibrationOperator(Substitute.For<ILogger<HandEyeCalibrationOperator>>());
        var op = CreateCalibrationOperator("eye_to_hand");
        var (robotPoses, boardPoses, expectedCameraToBase) = CreateSyntheticEyeToHandDataset();

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var estimated = ExtractHandEyeTransform(result);

        TranslationError(estimated, expectedCameraToBase).Should().BeLessThan(0.005);
        RotationErrorDegrees(estimated, expectedCameraToBase).Should().BeLessThan(0.5);
        var outputData = result.OutputData!;
        outputData["MatrixConvention"].Should().Be("CameraToBaseMatrix");
        outputData["CalibrationQuality"].Should().Be("good");
    }

    [Fact]
    public void Solver_WithSyntheticTruthSamples_ShouldKeepDocumentedMatrixConventions()
    {
        var (eyeInHandRobotPoses, eyeInHandBoardPoses, expectedCameraToTool) = CreateSyntheticEyeInHandDataset();
        var eyeInHand = HandEyeCalibrationSolver.Solve(
            eyeInHandRobotPoses,
            eyeInHandBoardPoses,
            RobotHandEyeCalibrationType.EyeInHand,
            HandEyeCalibrationMethod.TSAI);

        eyeInHand.Success.Should().BeTrue(eyeInHand.ErrorMessage);
        eyeInHand.MatrixConvention.Should().Be(HandEyeCalibrationSolver.EyeInHandMatrixConvention);
        HandEyeCalibrationSolver.MatrixStorageConvention.Should().Contain("p_target = p_source * matrix");
        TranslationError(eyeInHand.HandEyeMatrix, expectedCameraToTool).Should().BeLessThan(0.005);
        RotationErrorDegrees(eyeInHand.HandEyeMatrix, expectedCameraToTool).Should().BeLessThan(0.5);
        TranslationError(eyeInHand.InverseHandEyeMatrix, Invert(expectedCameraToTool)).Should().BeLessThan(0.005);

        var (eyeToHandRobotPoses, eyeToHandBoardPoses, expectedCameraToBase) = CreateSyntheticEyeToHandDataset();
        var eyeToHand = HandEyeCalibrationSolver.Solve(
            eyeToHandRobotPoses,
            eyeToHandBoardPoses,
            RobotHandEyeCalibrationType.EyeToHand,
            HandEyeCalibrationMethod.TSAI);

        eyeToHand.Success.Should().BeTrue(eyeToHand.ErrorMessage);
        eyeToHand.MatrixConvention.Should().Be(HandEyeCalibrationSolver.EyeToHandMatrixConvention);
        TranslationError(eyeToHand.HandEyeMatrix, expectedCameraToBase).Should().BeLessThan(0.005);
        RotationErrorDegrees(eyeToHand.HandEyeMatrix, expectedCameraToBase).Should().BeLessThan(0.5);
        TranslationError(eyeToHand.InverseHandEyeMatrix, Invert(expectedCameraToBase)).Should().BeLessThan(0.005);
    }

    [Fact]
    public async Task ValidatorOperator_WithConsistentMatrix_ShouldProduceReport()
    {
        var calibrationOperator = new HandEyeCalibrationOperator(Substitute.For<ILogger<HandEyeCalibrationOperator>>());
        var validatorOperator = new HandEyeCalibrationValidatorOperator(Substitute.For<ILogger<HandEyeCalibrationValidatorOperator>>());
        var calibrationOp = CreateCalibrationOperator("eye_in_hand");
        var validatorOp = CreateValidatorOperator("eye_in_hand");
        var (robotPoses, boardPoses, _) = CreateSyntheticEyeInHandDataset();

        var calibrationResult = await calibrationOperator.ExecuteAsync(calibrationOp, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses
        });

        calibrationResult.IsSuccess.Should().BeTrue(calibrationResult.ErrorMessage);

        var validationResult = await validatorOperator.ExecuteAsync(validatorOp, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses,
            ["CalibrationData"] = calibrationResult.OutputData!["CalibrationData"]
        });

        validationResult.IsSuccess.Should().BeTrue(validationResult.ErrorMessage);
        validationResult.OutputData!["Quality"].Should().Be("good");
        Convert.ToDouble(validationResult.OutputData["MeanError"]).Should().BeLessThan(0.001);
        validationResult.OutputData["SuggestedValidationPoses"].Should().BeOfType<string>();
    }

    [Fact]
    public async Task ValidatorOperator_WithPerturbedEyeToHandMatrix_ShouldIncreaseError()
    {
        var calibrationOperator = new HandEyeCalibrationOperator(Substitute.For<ILogger<HandEyeCalibrationOperator>>());
        var validatorOperator = new HandEyeCalibrationValidatorOperator(Substitute.For<ILogger<HandEyeCalibrationValidatorOperator>>());
        var calibrationOp = CreateCalibrationOperator("eye_to_hand");
        var validatorOp = CreateValidatorOperator("eye_to_hand");
        var (robotPoses, boardPoses, _) = CreateSyntheticEyeToHandDataset();

        var calibrationResult = await calibrationOperator.ExecuteAsync(calibrationOp, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses
        });

        calibrationResult.IsSuccess.Should().BeTrue(calibrationResult.ErrorMessage);

        var calibrationData = calibrationResult.OutputData!["CalibrationData"].Should().BeOfType<string>().Subject;
        CalibrationBundleV2Json.TryDeserialize(calibrationData, out var bundle, out var error).Should().BeTrue(error);
        bundle.Transform3D.Should().NotBeNull();
        CalibrationBundleV2PoseHelpers.TryToMatrix4x4(bundle.Transform3D!.Matrix, out var handEyeMatrix, out var matrixError).Should().BeTrue(matrixError);
        handEyeMatrix.M41 += 0.03f;
        handEyeMatrix.M42 -= 0.02f;
        bundle.Transform3D.Matrix = CalibrationBundleV2PoseHelpers.ToJaggedMatrix4x4(handEyeMatrix);

        var validationResult = await validatorOperator.ExecuteAsync(validatorOp, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses,
            ["CalibrationData"] = CalibrationBundleV2Json.Serialize(bundle)
        });

        validationResult.IsSuccess.Should().BeTrue(validationResult.ErrorMessage);
        Convert.ToDouble(validationResult.OutputData!["MeanError"]).Should().BeGreaterThan(0.005);
        validationResult.OutputData["Quality"].Should().NotBe("good");
    }

    [Theory]
    [InlineData("TSAI")]
    [InlineData("park")]
    [InlineData("HORAUD")]
    [InlineData("andreff")]
    [InlineData("DANIILIDIS")]
    public async Task ExecuteAsync_WithJsonPoseInputsAndAllSupportedMethods_ShouldRecoverValidSe3Transform(string method)
    {
        var sut = new HandEyeCalibrationOperator(Substitute.For<ILogger<HandEyeCalibrationOperator>>());
        var op = new Operator("handeye", OperatorType.HandEyeCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("CalibrationType", "eye_in_hand", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "string"));
        op.AddParameter(TestHelpers.CreateParameter("CameraMatrix", "[[800, 0, 320], [0, 800, 240], [0, 0, 1]]", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DistortionCoeffs", "[0.01, -0.02, 0.0, 0.0, 0.0]", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "hand-eye-calibration-asset", "string"));

        var (robotPoses, boardPoses, expectedCameraToTool) = CreateSyntheticEyeInHandDataset();
        var robotPosesJson = "[" + string.Join(",", robotPoses.Select(Pose3DSerialization.ToJson)) + "]";
        var boardPosesJson = "[" + string.Join(",", boardPoses.Select(Pose3DSerialization.ToJson)) + "]";

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPosesJson,
            ["CalibrationBoardPoses"] = boardPosesJson
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var estimated = ExtractHandEyeTransform(result);
        TranslationError(estimated, expectedCameraToTool).Should().BeLessThan(0.005);
        RotationErrorDegrees(estimated, expectedCameraToTool).Should().BeLessThan(0.5);
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidParametersNonRigidPosesOrSingleAxisMotion_ShouldFailClosed()
    {
        var sut = new HandEyeCalibrationOperator(Substitute.For<ILogger<HandEyeCalibrationOperator>>());
        var (robotPoses, boardPoses, expectedCameraToTool) = CreateSyntheticEyeInHandDataset();

        // 1. 非法枚举数字字符串 "999"
        var badMethodOp = CreateCalibrationOperator("eye_in_hand");
        badMethodOp.Parameters.Single(p => p.Name == "Method").SetValue("999");
        var badMethodResult = await sut.ExecuteAsync(badMethodOp, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses
        });
        badMethodResult.IsSuccess.Should().BeFalse();

        // 2. 非法 CameraMatrix 字符串
        var badCameraOp = CreateCalibrationOperator("eye_in_hand");
        badCameraOp.Parameters.Single(p => p.Name == "CameraMatrix").SetValue("not-a-matrix");
        var badCameraResult = await sut.ExecuteAsync(badCameraOp, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses
        });
        badCameraResult.IsSuccess.Should().BeFalse();

        // 3. 含非均匀缩放的非正交位姿
        var scaledRobots = robotPoses.ToList();
        scaledRobots[0] = Matrix4x4.CreateScale(1.1f, 0.9f, 1.0f) * scaledRobots[0];
        var scaledResult = await sut.ExecuteAsync(CreateCalibrationOperator("eye_in_hand"), new Dictionary<string, object>
        {
            ["RobotPoses"] = scaledRobots,
            ["CalibrationBoardPoses"] = boardPoses
        });
        scaledResult.IsSuccess.Should().BeFalse();
        scaledResult.ErrorMessage.Should().Contain(HandEyeCalibrationCore.NonOrthogonalPoseErrorCode);

        // 4. 仅绕单轴（Z 轴偏航）平行旋转的退化轨迹
        var targetToBase = CreateTransform(new Vector3(0.450f, 0.120f, 0.250f), 0f, 0f, 0f);
        var invCameraToTool = Invert(expectedCameraToTool);
        var yawOnlyRobots = new List<Matrix4x4>();
        var yawOnlyBoards = new List<Matrix4x4>();
        foreach (var (tx, ty, tz, yaw) in new[]
                 {
                     (0.10f, 0.02f, 0.35f, -15f),
                     (0.14f, -0.03f, 0.33f, 10f),
                     (0.09f, 0.05f, 0.37f, 25f),
                     (0.16f, 0.01f, 0.36f, -30f)
                 })
        {
            var baseToTool = CreateTransform(new Vector3(tx, ty, tz), 0f, 0f, yaw);
            var targetToCamera = targetToBase * baseToTool * invCameraToTool;
            yawOnlyRobots.Add(baseToTool);
            yawOnlyBoards.Add(Invert(targetToCamera));
        }

        var singleAxisResult = await sut.ExecuteAsync(CreateCalibrationOperator("eye_in_hand"), new Dictionary<string, object>
        {
            ["RobotPoses"] = yawOnlyRobots,
            ["CalibrationBoardPoses"] = yawOnlyBoards
        });
        singleAxisResult.IsSuccess.Should().BeFalse();
        singleAxisResult.ErrorMessage.Should().Contain(HandEyeCalibrationCore.ParallelAxesTrajectoryErrorCode);
    }

    [Fact]
    public void Solver_WithUndefinedMethodOrReflectionPose_ShouldFailClosed()
    {
        var (robotPoses, boardPoses, _) = CreateSyntheticEyeInHandDataset();

        var undefinedMethod = HandEyeCalibrationSolver.Solve(
            robotPoses,
            boardPoses,
            RobotHandEyeCalibrationType.EyeInHand,
            (HandEyeCalibrationMethod)999);
        undefinedMethod.Success.Should().BeFalse();

        var reflectedBoards = boardPoses.ToList();
        reflectedBoards[2] = new Matrix4x4(
            -1f, 0f, 0f, 0f,
            0f, 1f, 0f, 0f,
            0f, 0f, 1f, 0f,
            0.1f, 0.2f, 0.4f, 1f);
        var reflectionSolved = HandEyeCalibrationSolver.Solve(
            robotPoses,
            reflectedBoards,
            RobotHandEyeCalibrationType.EyeInHand,
            HandEyeCalibrationMethod.TSAI);
        reflectionSolved.Success.Should().BeFalse();
        reflectionSolved.ErrorMessage.Should().Contain(HandEyeCalibrationCore.ReflectionPoseErrorCode);
    }

    [Fact]
    public async Task ExecuteAsync_With100SyntheticEyeInHandPoses_ShouldRecoverAccuratelyWithoutQuarticLatency()
    {
        var sut = new HandEyeCalibrationOperator(Substitute.For<ILogger<HandEyeCalibrationOperator>>());
        var op = CreateCalibrationOperator("eye_in_hand");
        var expectedCameraToTool = CreateTransform(new Vector3(0.030f, -0.015f, 0.080f), 5f, -8f, 12f);
        var targetToBase = CreateTransform(new Vector3(0.450f, 0.120f, 0.250f), 0f, 0f, 0f);
        var inverseCameraToTool = Invert(expectedCameraToTool);

        const int poseCount = 100;
        var robotPoses = new List<Matrix4x4>(poseCount);
        var boardPoses = new List<Matrix4x4>(poseCount);
        for (var i = 0; i < poseCount; i++)
        {
            var phase = i * 0.41f;
            var t = new Vector3(
                0.12f + 0.05f * MathF.Cos(phase),
                -0.02f + 0.05f * MathF.Sin(phase * 1.2f),
                0.34f + 0.04f * MathF.Sin(phase * 0.8f));
            var roll = 14f * MathF.Sin(phase);
            var pitch = 16f * MathF.Cos(phase * 0.9f);
            var yaw = 20f * MathF.Sin(phase * 0.6f + 0.4f);

            var baseToTool = CreateTransform(t, roll, pitch, yaw);
            var targetToCamera = targetToBase * baseToTool * inverseCameraToTool;
            robotPoses.Add(baseToTool);
            boardPoses.Add(Invert(targetToCamera));
        }

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var estimated = ExtractHandEyeTransform(result);
        TranslationError(estimated, expectedCameraToTool).Should().BeLessThan(0.005);
        RotationErrorDegrees(estimated, expectedCameraToTool).Should().BeLessThan(0.5);
    }

    private static Operator CreateCalibrationOperator(string calibrationType)
    {
        var op = new Operator("handeye", OperatorType.HandEyeCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("CalibrationType", calibrationType, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Method", "TSAI", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CameraMatrix", string.Empty, "string"));
        op.AddParameter(TestHelpers.CreateParameter("DistortionCoeffs", string.Empty, "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", "hand-eye-calibration-asset", "string"));
        return op;
    }

    private static Operator CreateValidatorOperator(string calibrationType)
    {
        var op = new Operator("handeye_validator", OperatorType.HandEyeCalibrationValidator, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("CalibrationType", calibrationType, "string"));
        return op;
    }

    private static (List<Matrix4x4> RobotPoses, List<Matrix4x4> BoardPoses, Matrix4x4 ExpectedCameraToTool) CreateSyntheticEyeInHandDataset()
    {
        var expectedCameraToTool = CreateTransform(new Vector3(0.030f, -0.015f, 0.080f), 5f, -8f, 12f);
        var targetToBase = CreateTransform(new Vector3(0.450f, 0.120f, 0.250f), 0f, 0f, 0f);
        var inverseCameraToTool = Invert(expectedCameraToTool);

        var robotPoses = new List<Matrix4x4>();
        var boardPoses = new List<Matrix4x4>();

        var samples = new[]
        {
            (new Vector3(0.10f, 0.02f, 0.35f), 0f, 5f, -8f),
            (new Vector3(0.12f, -0.04f, 0.32f), 6f, -4f, 15f),
            (new Vector3(0.08f, 0.06f, 0.38f), -10f, 7f, -12f),
            (new Vector3(0.15f, -0.01f, 0.40f), 8f, 9f, 4f),
            (new Vector3(0.18f, 0.03f, 0.34f), -6f, -7f, 18f),
            (new Vector3(0.11f, -0.06f, 0.36f), 11f, 3f, -16f),
            (new Vector3(0.16f, 0.08f, 0.42f), -12f, 10f, 9f),
            (new Vector3(0.09f, -0.02f, 0.31f), 4f, -9f, 20f),
            (new Vector3(0.14f, 0.01f, 0.39f), -8f, 6f, -5f)
        };

        foreach (var (translation, roll, pitch, yaw) in samples)
        {
            var baseToTool = CreateTransform(translation, roll, pitch, yaw);
            var targetToCamera = targetToBase * baseToTool * inverseCameraToTool;
            var cameraToTarget = Invert(targetToCamera);

            robotPoses.Add(baseToTool);
            boardPoses.Add(cameraToTarget);
        }

        return (robotPoses, boardPoses, expectedCameraToTool);
    }

    private static (List<Matrix4x4> RobotPoses, List<Matrix4x4> BoardPoses, Matrix4x4 ExpectedCameraToBase) CreateSyntheticEyeToHandDataset()
    {
        var expectedCameraToBase = CreateTransform(new Vector3(-0.220f, 0.080f, 0.550f), -2f, 11f, 18f);
        var targetToTool = CreateTransform(new Vector3(0.012f, -0.018f, 0.040f), 4f, -3f, 7f);
        var baseToCamera = Invert(expectedCameraToBase);

        var robotPoses = new List<Matrix4x4>();
        var boardPoses = new List<Matrix4x4>();

        var samples = new[]
        {
            (new Vector3(0.22f, -0.04f, 0.28f), 3f, 5f, -10f),
            (new Vector3(0.18f, 0.02f, 0.32f), -4f, 12f, 15f),
            (new Vector3(0.25f, 0.06f, 0.30f), 8f, -6f, 20f),
            (new Vector3(0.21f, -0.08f, 0.34f), -9f, 7f, -16f),
            (new Vector3(0.17f, 0.05f, 0.29f), 11f, -10f, 6f),
            (new Vector3(0.24f, -0.01f, 0.36f), -7f, 9f, 12f),
            (new Vector3(0.19f, 0.09f, 0.31f), 5f, -12f, -8f),
            (new Vector3(0.23f, -0.05f, 0.27f), -11f, 4f, 17f),
            (new Vector3(0.16f, 0.00f, 0.35f), 9f, 8f, -14f)
        };

        foreach (var (translation, roll, pitch, yaw) in samples)
        {
            var baseToTool = CreateTransform(translation, roll, pitch, yaw);
            var toolToBase = Invert(baseToTool);
            var targetToCamera = targetToTool * toolToBase * baseToCamera;
            var cameraToTarget = Invert(targetToCamera);

            robotPoses.Add(baseToTool);
            boardPoses.Add(cameraToTarget);
        }

        return (robotPoses, boardPoses, expectedCameraToBase);
    }

    private static Matrix4x4 CreateTransform(Vector3 translation, float rollDeg, float pitchDeg, float yawDeg)
    {
        var rotation = Matrix4x4.CreateFromYawPitchRoll(
            DegreesToRadians(yawDeg),
            DegreesToRadians(pitchDeg),
            DegreesToRadians(rollDeg));
        rotation.M41 = translation.X;
        rotation.M42 = translation.Y;
        rotation.M43 = translation.Z;
        rotation.M44 = 1f;
        return rotation;
    }

    private static Matrix4x4 Invert(Matrix4x4 matrix)
    {
        Matrix4x4.Invert(matrix, out var inverted).Should().BeTrue();
        return inverted;
    }

    private static double TranslationError(Matrix4x4 estimated, Matrix4x4 expected)
    {
        var estimatedTranslation = new Vector3(estimated.M41, estimated.M42, estimated.M43);
        var expectedTranslation = new Vector3(expected.M41, expected.M42, expected.M43);
        return (estimatedTranslation - expectedTranslation).Length();
    }

    private static double RotationErrorDegrees(Matrix4x4 estimated, Matrix4x4 expected)
    {
        var estimatedQ = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(estimated));
        var expectedQ = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(expected));
        var dot = Math.Abs((double)Quaternion.Dot(estimatedQ, expectedQ));
        dot = Math.Clamp(dot, 0d, 1d);
        return 2d * Math.Acos(dot) * (180d / Math.PI);
    }

    private static float DegreesToRadians(float degrees) => degrees * (MathF.PI / 180f);

    private static Matrix4x4 ExtractHandEyeTransform(OperatorExecutionOutput result)
    {
        var calibrationData = result.OutputData!["CalibrationData"].Should().BeOfType<string>().Subject;
        CalibrationBundleV2Json.TryDeserialize(calibrationData, out var bundle, out var error).Should().BeTrue(error);
        bundle.Transform3D.Should().NotBeNull();
        CalibrationBundleV2PoseHelpers.TryToMatrix4x4(bundle.Transform3D!.Matrix, out var matrix, out var matrixError).Should().BeTrue(matrixError);
        return matrix;
    }
}
