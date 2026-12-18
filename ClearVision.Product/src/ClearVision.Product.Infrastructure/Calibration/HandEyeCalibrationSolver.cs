using System.Numerics;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Calibration;

public enum RobotHandEyeCalibrationType
{
    EyeInHand = 0,
    EyeToHand = 1
}

public sealed class RobotHandEyeCalibrationResult
{
    public bool Success { get; init; }

    public string? ErrorMessage { get; init; }

    public RobotHandEyeCalibrationType CalibrationType { get; init; }

    public string Method { get; init; } = string.Empty;

    public Matrix4x4 HandEyeMatrix { get; init; } = Matrix4x4.Identity;

    public Matrix4x4 InverseHandEyeMatrix { get; init; } = Matrix4x4.Identity;

    public string MatrixConvention { get; init; } = string.Empty;

    public HandEyeValidationReport Validation { get; init; } = HandEyeValidationReport.Empty;
}

public static class HandEyeCalibrationSolver
{
    public const string EyeInHandMatrixConvention = "CameraToToolMatrix";
    public const string EyeToHandMatrixConvention = "CameraToBaseMatrix";
    public const string MatrixStorageConvention = "System.Numerics.Matrix4x4 row-vector transform: p_target = p_source * matrix.";

    public static RobotHandEyeCalibrationResult Solve(
        IReadOnlyList<Matrix4x4> baseToToolPoses,
        IReadOnlyList<Matrix4x4> cameraToTargetPoses,
        RobotHandEyeCalibrationType calibrationType,
        HandEyeCalibrationMethod method)
    {
        var methodText = Enum.IsDefined(typeof(HandEyeCalibrationMethod), method)
            ? method.ToString()
            : ((int)method).ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (!Enum.IsDefined(typeof(RobotHandEyeCalibrationType), calibrationType))
        {
            return new RobotHandEyeCalibrationResult
            {
                Success = false,
                ErrorMessage = $"[{HandEyeCalibrationCore.InvalidParameterErrorCode}] Unsupported calibration type: {calibrationType}",
                CalibrationType = calibrationType,
                Method = methodText
            };
        }

        if (!Enum.IsDefined(typeof(HandEyeCalibrationMethod), method))
        {
            return new RobotHandEyeCalibrationResult
            {
                Success = false,
                ErrorMessage = $"[{HandEyeCalibrationCore.InvalidParameterErrorCode}] Method must be TSAI, PARK, HORAUD, ANDREFF or DANIILIDIS.",
                CalibrationType = calibrationType,
                Method = methodText
            };
        }

        if (baseToToolPoses == null || cameraToTargetPoses == null)
        {
            return new RobotHandEyeCalibrationResult
            {
                Success = false,
                ErrorMessage = "Pose inputs are required.",
                CalibrationType = calibrationType,
                Method = methodText
            };
        }

        if (baseToToolPoses.Count != cameraToTargetPoses.Count)
        {
            return new RobotHandEyeCalibrationResult
            {
                Success = false,
                ErrorMessage = "Robot pose count must match calibration board pose count.",
                CalibrationType = calibrationType,
                Method = methodText
            };
        }

        if (baseToToolPoses.Count < 3)
        {
            return new RobotHandEyeCalibrationResult
            {
                Success = false,
                ErrorMessage = $"[{HandEyeCalibrationCore.InsufficientPosesErrorCode}] At least 3 pose pairs are required for hand-eye calibration.",
                CalibrationType = calibrationType,
                Method = methodText
            };
        }

        if (!HandEyeCalibrationCore.TryValidateRigidMatrix4x4Sequence(baseToToolPoses, "RobotPoses", out var coreRobotPoses, out var rigidError) ||
            !HandEyeCalibrationCore.TryValidateRigidMatrix4x4Sequence(cameraToTargetPoses, "CalibrationBoardPoses", out var coreBoardPoses, out rigidError))
        {
            return new RobotHandEyeCalibrationResult
            {
                Success = false,
                ErrorMessage = rigidError,
                CalibrationType = calibrationType,
                Method = methodText
            };
        }

        var coreConfig = HandEyeCalibrationCore.FromRobotCalibrationType(calibrationType);
        if (!HandEyeCalibrationCore.TryAnalyzeTrajectoryMotion(coreRobotPoses, coreBoardPoses, coreConfig, out _, out var motionError))
        {
            return new RobotHandEyeCalibrationResult
            {
                Success = false,
                ErrorMessage = motionError,
                CalibrationType = calibrationType,
                Method = methodText
            };
        }

        return SolvePrevalidated(
            baseToToolPoses,
            cameraToTargetPoses,
            coreRobotPoses,
            coreBoardPoses,
            calibrationType,
            method);
    }

    internal static RobotHandEyeCalibrationResult SolvePrevalidated(
        IReadOnlyList<Matrix4x4> baseToToolPoses,
        IReadOnlyList<Matrix4x4> cameraToTargetPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> coreRobotPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> coreBoardPoses,
        RobotHandEyeCalibrationType calibrationType,
        HandEyeCalibrationMethod method)
    {
        var methodText = Enum.IsDefined(typeof(HandEyeCalibrationMethod), method)
            ? method.ToString()
            : ((int)method).ToString(System.Globalization.CultureInfo.InvariantCulture);

        try
        {
            return calibrationType switch
            {
                RobotHandEyeCalibrationType.EyeInHand => SolveEyeInHand(baseToToolPoses, cameraToTargetPoses, coreRobotPoses, coreBoardPoses, method),
                RobotHandEyeCalibrationType.EyeToHand => SolveEyeToHand(baseToToolPoses, cameraToTargetPoses, coreRobotPoses, coreBoardPoses, method),
                _ => new RobotHandEyeCalibrationResult
                {
                    Success = false,
                    ErrorMessage = $"Unsupported calibration type: {calibrationType}",
                    CalibrationType = calibrationType,
                    Method = methodText
                }
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new RobotHandEyeCalibrationResult
            {
                Success = false,
                ErrorMessage = ex.Message,
                CalibrationType = calibrationType,
                Method = methodText
            };
        }
    }

    private static RobotHandEyeCalibrationResult SolveEyeInHand(
        IReadOnlyList<Matrix4x4> baseToToolPoses,
        IReadOnlyList<Matrix4x4> cameraToTargetPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> coreRobotPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> coreBoardPoses,
        HandEyeCalibrationMethod method)
    {
        var rotationsGripperToBase = new List<Mat>(coreRobotPoses.Count);
        var translationsGripperToBase = new List<Mat>(coreRobotPoses.Count);
        var rotationsTargetToCamera = new List<Mat>(coreBoardPoses.Count);
        var translationsTargetToCamera = new List<Mat>(coreBoardPoses.Count);

        try
        {
            for (var i = 0; i < coreRobotPoses.Count; i++)
            {
                var gripperToBase = HandEyeCalibrationCore.InvertRigidPose(coreRobotPoses[i]);
                var targetToCamera = HandEyeCalibrationCore.InvertRigidPose(coreBoardPoses[i]);

                rotationsGripperToBase.Add(ToRotationMat(in gripperToBase));
                translationsGripperToBase.Add(ToTranslationMat(in gripperToBase));
                rotationsTargetToCamera.Add(ToRotationMat(in targetToCamera));
                translationsTargetToCamera.Add(ToTranslationMat(in targetToCamera));
            }

            using var rotationCameraToTool = new Mat();
            using var translationCameraToTool = new Mat();
            Cv2.CalibrateHandEye(
                rotationsGripperToBase,
                translationsGripperToBase,
                rotationsTargetToCamera,
                translationsTargetToCamera,
                rotationCameraToTool,
                translationCameraToTool,
                method);

            if (!TryExtractVerifiedSe3Output(
                    rotationCameraToTool,
                    translationCameraToTool,
                    out var handEyeMatrix,
                    out var inverseHandEyeMatrix,
                    out var outputError))
            {
                return new RobotHandEyeCalibrationResult
                {
                    Success = false,
                    ErrorMessage = outputError,
                    CalibrationType = RobotHandEyeCalibrationType.EyeInHand,
                    Method = method.ToString()
                };
            }

            var validation = HandEyeCalibrationValidator.Validate(
                baseToToolPoses,
                cameraToTargetPoses,
                handEyeMatrix,
                RobotHandEyeCalibrationType.EyeInHand);

            return new RobotHandEyeCalibrationResult
            {
                Success = true,
                CalibrationType = RobotHandEyeCalibrationType.EyeInHand,
                Method = method.ToString(),
                HandEyeMatrix = handEyeMatrix,
                InverseHandEyeMatrix = inverseHandEyeMatrix,
                MatrixConvention = EyeInHandMatrixConvention,
                Validation = validation
            };
        }
        finally
        {
            DisposeAll(rotationsGripperToBase);
            DisposeAll(translationsGripperToBase);
            DisposeAll(rotationsTargetToCamera);
            DisposeAll(translationsTargetToCamera);
        }
    }

    private static RobotHandEyeCalibrationResult SolveEyeToHand(
        IReadOnlyList<Matrix4x4> baseToToolPoses,
        IReadOnlyList<Matrix4x4> cameraToTargetPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> coreRobotPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> coreBoardPoses,
        HandEyeCalibrationMethod method)
    {
        var rotationsBaseToTool = new List<Mat>(coreRobotPoses.Count);
        var translationsBaseToTool = new List<Mat>(coreRobotPoses.Count);
        var rotationsTargetToCamera = new List<Mat>(coreBoardPoses.Count);
        var translationsTargetToCamera = new List<Mat>(coreBoardPoses.Count);

        try
        {
            for (var i = 0; i < coreRobotPoses.Count; i++)
            {
                var baseToTool = HandEyeCalibrationCore.NormalizePoseToSe3(coreRobotPoses[i]);
                var targetToCamera = HandEyeCalibrationCore.InvertRigidPose(coreBoardPoses[i]);

                rotationsBaseToTool.Add(ToRotationMat(in baseToTool));
                translationsBaseToTool.Add(ToTranslationMat(in baseToTool));
                rotationsTargetToCamera.Add(ToRotationMat(in targetToCamera));
                translationsTargetToCamera.Add(ToTranslationMat(in targetToCamera));
            }

            using var rotationCameraToBase = new Mat();
            using var translationCameraToBase = new Mat();
            Cv2.CalibrateHandEye(
                rotationsBaseToTool,
                translationsBaseToTool,
                rotationsTargetToCamera,
                translationsTargetToCamera,
                rotationCameraToBase,
                translationCameraToBase,
                method);

            if (!TryExtractVerifiedSe3Output(
                    rotationCameraToBase,
                    translationCameraToBase,
                    out var handEyeMatrix,
                    out var inverseHandEyeMatrix,
                    out var outputError))
            {
                return new RobotHandEyeCalibrationResult
                {
                    Success = false,
                    ErrorMessage = outputError,
                    CalibrationType = RobotHandEyeCalibrationType.EyeToHand,
                    Method = method.ToString()
                };
            }

            var validation = HandEyeCalibrationValidator.Validate(
                baseToToolPoses,
                cameraToTargetPoses,
                handEyeMatrix,
                RobotHandEyeCalibrationType.EyeToHand);

            return new RobotHandEyeCalibrationResult
            {
                Success = true,
                CalibrationType = RobotHandEyeCalibrationType.EyeToHand,
                Method = method.ToString(),
                HandEyeMatrix = handEyeMatrix,
                InverseHandEyeMatrix = inverseHandEyeMatrix,
                MatrixConvention = EyeToHandMatrixConvention,
                Validation = validation
            };
        }
        finally
        {
            DisposeAll(rotationsBaseToTool);
            DisposeAll(translationsBaseToTool);
            DisposeAll(rotationsTargetToCamera);
            DisposeAll(translationsTargetToCamera);
        }
    }

    internal static Matrix4x4 Invert(Matrix4x4 matrix)
    {
        if (!Matrix4x4.Invert(matrix, out var inverted))
        {
            throw new InvalidOperationException("Pose matrix is not invertible.");
        }

        return inverted;
    }

    internal static Matrix4x4 AverageTransforms(IReadOnlyList<Matrix4x4> transforms)
    {
        if (transforms.Count == 0)
        {
            return Matrix4x4.Identity;
        }

        var translation = Vector3.Zero;
        foreach (var transform in transforms)
        {
            translation += new Vector3(transform.M41, transform.M42, transform.M43);
        }

        translation /= transforms.Count;
        var rotation = AverageQuaternion(transforms.Select(Quaternion.CreateFromRotationMatrix));

        var averaged = Matrix4x4.CreateFromQuaternion(rotation);
        averaged.M41 = translation.X;
        averaged.M42 = translation.Y;
        averaged.M43 = translation.Z;
        averaged.M44 = 1f;
        return averaged;
    }

    internal static double RotationErrorDegrees(Matrix4x4 left, Matrix4x4 right)
    {
        var q1 = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(left));
        var q2 = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(right));
        var dot = Math.Abs((double)Quaternion.Dot(q1, q2));
        dot = Math.Clamp(dot, 0d, 1d);
        return 2d * Math.Acos(dot) * (180d / Math.PI);
    }

    private static Quaternion AverageQuaternion(IEnumerable<Quaternion> quaternions)
    {
        var normalized = quaternions.Select(Quaternion.Normalize).ToList();
        if (normalized.Count == 0)
        {
            return Quaternion.Identity;
        }

        var reference = normalized[0];
        var sum = Vector4.Zero;
        foreach (var quaternion in normalized)
        {
            var q = Quaternion.Dot(reference, quaternion) < 0f
                ? new Quaternion(-quaternion.X, -quaternion.Y, -quaternion.Z, -quaternion.W)
                : quaternion;

            sum += new Vector4(q.X, q.Y, q.Z, q.W);
        }

        if (sum.LengthSquared() <= 1e-12f)
        {
            return reference;
        }

        var averaged = new Quaternion(sum.X, sum.Y, sum.Z, sum.W);
        return Quaternion.Normalize(averaged);
    }

    private static Mat ToRotationMat(in HandEyeCalibrationPoseMatrix matrix)
    {
        var mat = new Mat(3, 3, MatType.CV_64FC1);
        mat.Set(0, 0, matrix.M11);
        mat.Set(0, 1, matrix.M21);
        mat.Set(0, 2, matrix.M31);
        mat.Set(1, 0, matrix.M12);
        mat.Set(1, 1, matrix.M22);
        mat.Set(1, 2, matrix.M32);
        mat.Set(2, 0, matrix.M13);
        mat.Set(2, 1, matrix.M23);
        mat.Set(2, 2, matrix.M33);
        return mat;
    }

    private static Mat ToTranslationMat(in HandEyeCalibrationPoseMatrix matrix)
    {
        var mat = new Mat(3, 1, MatType.CV_64FC1);
        mat.Set(0, 0, matrix.M41);
        mat.Set(1, 0, matrix.M42);
        mat.Set(2, 0, matrix.M43);
        return mat;
    }

    private static bool TryExtractVerifiedSe3Output(
        Mat rotation,
        Mat translation,
        out Matrix4x4 handEyeMatrix,
        out Matrix4x4 inverseHandEyeMatrix,
        out string error)
    {
        handEyeMatrix = Matrix4x4.Identity;
        inverseHandEyeMatrix = Matrix4x4.Identity;
        error = string.Empty;

        if (rotation.Empty() || rotation.Rows != 3 || rotation.Cols != 3)
        {
            error = $"[{HandEyeCalibrationCore.InvalidSolverOutputErrorCode}] Solver returned invalid rotation matrix shape.";
            return false;
        }

        var isColVec = !translation.Empty() && translation.Rows == 3 && translation.Cols == 1;
        var isRowVec = !translation.Empty() && translation.Rows == 1 && translation.Cols == 3;
        if (!isColVec && !isRowVec)
        {
            error = $"[{HandEyeCalibrationCore.InvalidSolverOutputErrorCode}] Solver returned invalid translation vector shape.";
            return false;
        }

        var rCol = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                var val = rotation.At<double>(r, c);
                if (!double.IsFinite(val))
                {
                    error = $"[{HandEyeCalibrationCore.InvalidSolverOutputErrorCode}] Solver returned non-finite rotation entry at ({r},{c}).";
                    return false;
                }

                rCol[r, c] = val;
            }
        }

        var tx = isColVec ? translation.At<double>(0, 0) : translation.At<double>(0, 0);
        var ty = isColVec ? translation.At<double>(1, 0) : translation.At<double>(0, 1);
        var tz = isColVec ? translation.At<double>(2, 0) : translation.At<double>(0, 2);
        if (!double.IsFinite(tx) || !double.IsFinite(ty) || !double.IsFinite(tz))
        {
            error = $"[{HandEyeCalibrationCore.InvalidSolverOutputErrorCode}] Solver returned non-finite translation vector.";
            return false;
        }

        var rawPose = HandEyeCalibrationPoseMatrix.FromColumnRotationAndTranslation(rCol, (tx, ty, tz));
        var rigidCheck = HandEyeCalibrationCore.EvaluateRigidPose(
            in rawPose,
            orthogonalityTolerance: 1e-3,
            determinantTolerance: 1e-3,
            perspectiveTolerance: 1e-4);
        if (!rigidCheck.IsValid)
        {
            error = $"[{HandEyeCalibrationCore.InvalidSolverOutputErrorCode}] Solver output failed SE(3) verification: {rigidCheck.ErrorMessage}";
            return false;
        }

        var projectedPose = HandEyeCalibrationCore.NormalizePoseToSe3(in rawPose);
        var invertedPose = HandEyeCalibrationCore.InvertRigidPose(in projectedPose);

        if (!projectedPose.TryToMatrix4x4(out handEyeMatrix) ||
            !invertedPose.TryToMatrix4x4(out inverseHandEyeMatrix) ||
            !Matrix4x4.Invert(handEyeMatrix, out _))
        {
            error = $"[{HandEyeCalibrationCore.InvalidSolverOutputErrorCode}] Solved hand-eye matrix overflowed float range or is non-invertible.";
            return false;
        }

        return true;
    }

    private static void DisposeAll(IEnumerable<Mat> mats)
    {
        foreach (var mat in mats)
        {
            mat.Dispose();
        }
    }
}
