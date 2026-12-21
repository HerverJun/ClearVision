using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class HandEyeCalibrationValidatorOperatorTests
{
    [Theory]
    [InlineData("eye_in_hand")]
    [InlineData("eye_in_hand|眼在手上")]
    [InlineData(" EYE_IN_HAND ")]
    public async Task ExecuteAsync_EyeInHandWithConsistentPoses_ShouldReturnGoodQualityAndAcceptedBundle(string calibrationType)
    {
        var sut = CreateSut();
        var op = CreateValidatorOperator(calibrationType);
        var (robotPoses, boardPoses, expectedMatrix) = CreateSyntheticDataset(RobotHandEyeCalibrationType.EyeInHand);
        var inputBundleJson = CreateHandEyeBundleJson(expectedMatrix, RobotHandEyeCalibrationType.EyeInHand);

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses,
            ["CalibrationData"] = inputBundleJson
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var output = result.OutputData!;
        output.Keys.Should().Contain(
        [
            "CalibrationData",
            "MeanError",
            "MaxError",
            "MeanRotationError",
            "Quality",
            "HtmlReport",
            "Suggestions",
            "SuggestedValidationPoses"
        ]);

        var meanError = Convert.ToDouble(output["MeanError"], CultureInfo.InvariantCulture);
        var maxError = Convert.ToDouble(output["MaxError"], CultureInfo.InvariantCulture);
        var meanRotError = Convert.ToDouble(output["MeanRotationError"], CultureInfo.InvariantCulture);

        double.IsFinite(meanError).Should().BeTrue();
        double.IsFinite(maxError).Should().BeTrue();
        double.IsFinite(meanRotError).Should().BeTrue();
        meanError.Should().BeLessThan(0.0005);
        maxError.Should().BeLessThan(0.0010);
        meanRotError.Should().BeLessThan(0.5);
        output["Quality"].Should().Be("good");

        var outputBundleJson = output["CalibrationData"].Should().BeOfType<string>().Subject;
        CalibrationBundleV2Json.TryDeserialize(outputBundleJson, out var outputBundle, out var err).Should().BeTrue(err);
        outputBundle.CalibrationKind.Should().Be(CalibrationKindV2.HandEye);
        outputBundle.TransformModel.Should().Be(TransformModelV2.Rigid3D);
        outputBundle.ProducerOperator.Should().Be(nameof(HandEyeCalibrationValidatorOperator));
        outputBundle.Quality.Accepted.Should().BeTrue();
        outputBundle.Quality.InlierCount.Should().Be(robotPoses.Count);
    }

    [Theory]
    [InlineData("eye_to_hand")]
    [InlineData("eye_to_hand|眼在手外")]
    [InlineData(" EYE_TO_HAND ")]
    public async Task ExecuteAsync_EyeToHandWithFairAndPoorPerturbations_ShouldClassifyQualityAndGateAcceptance(string calibrationType)
    {
        var sut = CreateSut();
        var op = CreateValidatorOperator(calibrationType);
        var (robotPoses, boardPoses, expectedMatrix) = CreateSyntheticDataset(RobotHandEyeCalibrationType.EyeToHand);

        // 1. 一致手眼矩阵 -> good & Accepted = true
        var goodResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses,
            ["CalibrationData"] = CreateHandEyeBundleJson(expectedMatrix, RobotHandEyeCalibrationType.EyeToHand)
        });
        goodResult.IsSuccess.Should().BeTrue(goodResult.ErrorMessage);
        goodResult.OutputData!["Quality"].Should().Be("good");

        // 2. 在右乘方向注入纯旋转扰动 (~0.9 deg)：Invert(pose * deltaRot) = Invert(deltaRot) * Invert(pose)，不改变闭环平移但使旋转残差落入 fair 区间 (0.5 < meanRotErr <= 1.5)
        var slightlyRotatedBoards = boardPoses.Select((pose, idx) =>
        {
            var deltaDeg = idx % 2 == 0 ? 0.9f : -0.9f;
            var deltaRot = Matrix4x4.CreateRotationZ(deltaDeg * (MathF.PI / 180f));
            return pose * deltaRot;
        }).ToList();

        var fairResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = slightlyRotatedBoards,
            ["CalibrationData"] = CreateHandEyeBundleJson(expectedMatrix, RobotHandEyeCalibrationType.EyeToHand)
        });
        fairResult.IsSuccess.Should().BeTrue(fairResult.ErrorMessage);
        fairResult.OutputData!["Quality"].Should().Be("fair");
        CalibrationBundleV2Json.TryDeserialize((string)fairResult.OutputData["CalibrationData"], out var fairBundle, out _).Should().BeTrue();
        fairBundle.Quality.Accepted.Should().BeTrue();

        // 3. 显著偏移手眼矩阵 -> poor & Accepted = false
        var poorMatrix = expectedMatrix;
        poorMatrix.M41 += 0.035f;
        poorMatrix.M42 -= 0.025f;
        var poorResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses,
            ["CalibrationData"] = CreateHandEyeBundleJson(poorMatrix, RobotHandEyeCalibrationType.EyeToHand)
        });
        poorResult.IsSuccess.Should().BeTrue(poorResult.ErrorMessage);
        poorResult.OutputData!["Quality"].Should().Be("poor");
        CalibrationBundleV2Json.TryDeserialize((string)poorResult.OutputData["CalibrationData"], out var poorBundle, out _).Should().BeTrue();
        poorBundle.Quality.Accepted.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidCalibrationTypeOrConfigurationMismatch_ShouldFailClosedWithoutFallback()
    {
        var sut = CreateSut();
        var (robotPoses, boardPoses, expectedMatrix) = CreateSyntheticDataset(RobotHandEyeCalibrationType.EyeInHand);
        var eyeInHandBundle = CreateHandEyeBundleJson(expectedMatrix, RobotHandEyeCalibrationType.EyeInHand);

        // 1. 非法枚举值在 ExecuteAsync 中同样严格失败关闭，绝不回退 eye_in_hand 或抛未捕获异常
        var invalidTypeOp = CreateValidatorOperator("invalid_mode");
        sut.ValidateParameters(invalidTypeOp).IsValid.Should().BeFalse();
        var invalidExec = await sut.ExecuteAsync(invalidTypeOp, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses,
            ["CalibrationData"] = eyeInHandBundle
        });
        invalidExec.IsSuccess.Should().BeFalse();
        invalidExec.ErrorMessage.Should().Contain(HandEyeCalibrationValidatorCore.InvalidParameterErrorCode);

        // 2. EyeInHand 标定包传入 eye_to_hand 验证器 -> 构型冲突拦截
        var mismatchOp = CreateValidatorOperator("eye_to_hand");
        var mismatchExec = await sut.ExecuteAsync(mismatchOp, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses,
            ["CalibrationData"] = eyeInHandBundle
        });
        mismatchExec.IsSuccess.Should().BeFalse();
        mismatchExec.ErrorMessage.Should().Contain(HandEyeCalibrationValidatorCore.ConfigurationMismatchErrorCode);
    }

    [Fact]
    public async Task ExecuteAsync_WithSinglePoseOrNonRigidPoses_ShouldFailClosed()
    {
        var sut = CreateSut();
        var op = CreateValidatorOperator("eye_in_hand");
        var (robotPoses, boardPoses, expectedMatrix) = CreateSyntheticDataset(RobotHandEyeCalibrationType.EyeInHand);
        var validBundle = CreateHandEyeBundleJson(expectedMatrix, RobotHandEyeCalibrationType.EyeInHand);

        // 1. 单组位姿（防止任意错误矩阵在 N=1 下伪造 0 残差 good 质量）
        var singlePoseResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses.Take(1).ToList(),
            ["CalibrationBoardPoses"] = boardPoses.Take(1).ToList(),
            ["CalibrationData"] = validBundle
        });
        singlePoseResult.IsSuccess.Should().BeFalse();
        singlePoseResult.ErrorMessage.Should().Contain(HandEyeCalibrationValidatorCore.InsufficientPosesErrorCode);

        // 2. RobotPoses 中含左手镜像反射矩阵 (det = -1)
        var reflectedRobots = robotPoses.ToList();
        reflectedRobots[1] = new Matrix4x4(
            -1f, 0f, 0f, 0f,
            0f, 1f, 0f, 0f,
            0f, 0f, 1f, 0f,
            0.1f, 0.02f, 0.35f, 1f);
        var reflectionResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = reflectedRobots,
            ["CalibrationBoardPoses"] = boardPoses,
            ["CalibrationData"] = validBundle
        });
        reflectionResult.IsSuccess.Should().BeFalse();
        reflectionResult.ErrorMessage.Should().Contain(HandEyeCalibrationValidatorCore.ReflectionPoseErrorCode);

        // 3. CalibrationBoardPoses 中含缩放非正交矩阵
        var scaledBoards = boardPoses.ToList();
        scaledBoards[2] = Matrix4x4.CreateScale(1.1f, 0.95f, 1.0f) * scaledBoards[2];
        var scaledResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = scaledBoards,
            ["CalibrationData"] = validBundle
        });
        scaledResult.IsSuccess.Should().BeFalse();
        scaledResult.ErrorMessage.Should().Contain(HandEyeCalibrationValidatorCore.NonOrthogonalPoseErrorCode);
    }

    [Fact]
    public async Task ExecuteAsync_UnderDeDeCultureAndHtmlPayload_ShouldKeepInvariantFormattingEscapeHtmlAndHonorCancellation()
    {
        var sut = CreateSut();
        var op = CreateValidatorOperator("eye_in_hand");
        var (robotPoses, boardPoses, expectedMatrix) = CreateSyntheticDataset(RobotHandEyeCalibrationType.EyeInHand);
        var bundleWithHtmlMeta = CreateHandEyeBundleJson(
            expectedMatrix,
            RobotHandEyeCalibrationType.EyeInHand,
            sourceFrame: "cam_<script>bad()</script>",
            targetFrame: "robot_tool_<tag>",
            unit: "m&deg");

        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var exec = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["RobotPoses"] = JsonSerializer.Serialize(robotPoses.Select(ToRowMajorJagged).ToArray()),
                ["CalibrationBoardPoses"] = JsonSerializer.Serialize(boardPoses.Select(ToRowMajorJagged).ToArray()),
                ["CalibrationData"] = bundleWithHtmlMeta
            });

            exec.IsSuccess.Should().BeTrue(exec.ErrorMessage);
            var html = (string)exec.OutputData!["HtmlReport"];
            html.Should().NotContain("<script>");
            html.Should().NotContain("<tag>");
            html.Should().Contain("&lt;script&gt;bad()&lt;/script&gt;");
            html.Should().NotContain("0,000");

            var suggestedJson = (string)exec.OutputData["SuggestedValidationPoses"];
            using var doc = JsonDocument.Parse(suggestedJson);
            doc.RootElement.GetArrayLength().Should().Be(8);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<Task> canceledAct = async () => await sut.ExecuteAsync(
            op,
            new Dictionary<string, object>
            {
                ["RobotPoses"] = robotPoses,
                ["CalibrationBoardPoses"] = boardPoses,
                ["CalibrationData"] = bundleWithHtmlMeta
            },
            cts.Token);
        await canceledAct.Should().ThrowAsync<OperationCanceledException>();
    }

    private static HandEyeCalibrationValidatorOperator CreateSut() =>
        new(NullLogger<HandEyeCalibrationValidatorOperator>.Instance);

    private static Operator CreateValidatorOperator(string calibrationType)
    {
        var op = new Operator("handeye_validator", OperatorType.HandEyeCalibrationValidator, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("CalibrationType", calibrationType, "string"));
        return op;
    }

    private static string CreateHandEyeBundleJson(
        Matrix4x4 matrix,
        RobotHandEyeCalibrationType type,
        string sourceFrame = "camera",
        string? targetFrame = null,
        string unit = "m")
    {
        Matrix4x4.Invert(matrix, out var inv);
        return CalibrationBundleV2Json.Serialize(new CalibrationBundleV2
        {
            CalibrationKind = CalibrationKindV2.HandEye,
            TransformModel = TransformModelV2.Rigid3D,
            SourceFrame = sourceFrame,
            TargetFrame = targetFrame ?? (type == RobotHandEyeCalibrationType.EyeInHand ? "tool" : "base"),
            Unit = unit,
            Transform3D = new CalibrationTransform3DV2
            {
                Model = TransformModelV2.Rigid3D,
                Matrix = CalibrationBundleV2PoseHelpers.ToJaggedMatrix4x4(matrix),
                InverseMatrix = CalibrationBundleV2PoseHelpers.ToJaggedMatrix4x4(inv)
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = true,
                InlierCount = 9,
                TotalSampleCount = 9,
                Diagnostics = [$"calibration_type={type}"]
            },
            ProducerOperator = "SyntheticTest"
        });
    }

    private static (List<Matrix4x4> RobotPoses, List<Matrix4x4> BoardPoses, Matrix4x4 ExpectedMatrix) CreateSyntheticDataset(
        RobotHandEyeCalibrationType type)
    {
        var samples = new (Vector3 Translation, float Roll, float Pitch, float Yaw)[]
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

        var robotPoses = new List<Matrix4x4>(samples.Length);
        var boardPoses = new List<Matrix4x4>(samples.Length);

        if (type == RobotHandEyeCalibrationType.EyeInHand)
        {
            var expectedCameraToTool = CreateTransform(new Vector3(0.030f, -0.015f, 0.080f), 5f, -8f, 12f);
            var targetToBase = CreateTransform(new Vector3(0.450f, 0.120f, 0.250f), 0f, 0f, 0f);
            Matrix4x4.Invert(expectedCameraToTool, out var invCamToTool);

            foreach (var (t, r, p, y) in samples)
            {
                var baseToTool = CreateTransform(t, r, p, y);
                var targetToCamera = targetToBase * baseToTool * invCamToTool;
                Matrix4x4.Invert(targetToCamera, out var cameraToTarget);
                robotPoses.Add(baseToTool);
                boardPoses.Add(cameraToTarget);
            }

            return (robotPoses, boardPoses, expectedCameraToTool);
        }
        else
        {
            var expectedCameraToBase = CreateTransform(new Vector3(-0.220f, 0.080f, 0.550f), -2f, 11f, 18f);
            var targetToTool = CreateTransform(new Vector3(0.012f, -0.018f, 0.040f), 4f, -3f, 7f);
            Matrix4x4.Invert(expectedCameraToBase, out var baseToCamera);

            foreach (var (t, r, p, y) in samples)
            {
                var baseToTool = CreateTransform(t, r, p, y);
                Matrix4x4.Invert(baseToTool, out var toolToBase);
                var targetToCamera = targetToTool * toolToBase * baseToCamera;
                Matrix4x4.Invert(targetToCamera, out var cameraToTarget);
                robotPoses.Add(baseToTool);
                boardPoses.Add(cameraToTarget);
            }

            return (robotPoses, boardPoses, expectedCameraToBase);
        }
    }

    private static Matrix4x4 CreateTransform(Vector3 translation, float rollDeg, float pitchDeg, float yawDeg)
    {
        var rot = Matrix4x4.CreateFromYawPitchRoll(
            yawDeg * (MathF.PI / 180f),
            pitchDeg * (MathF.PI / 180f),
            rollDeg * (MathF.PI / 180f));
        rot.M41 = translation.X;
        rot.M42 = translation.Y;
        rot.M43 = translation.Z;
        rot.M44 = 1f;
        return rot;
    }

    private static double[][] ToRowMajorJagged(Matrix4x4 m) =>
    [
        [m.M11, m.M12, m.M13, m.M14],
        [m.M21, m.M22, m.M23, m.M24],
        [m.M31, m.M32, m.M33, m.M34],
        [m.M41, m.M42, m.M43, m.M44]
    ];
}
