// HandEyeCalibrationCore.cs
// 机器人手眼标定纯托管核心引擎（零 OpenCV 依赖）
// 涵盖文化无关严格参数与多格式位姿解析、SE(3) 刚体正交性/行列式门禁、轨迹退化前置校验、
// 双精度 Park (so(3) 李代数对数 SVD) 与 Tsai 闭式 AX=XB 求解及闭环一致性残差评估。

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum HandEyeCalibrationConfigurationKind
{
    EyeInHand = 0,
    EyeToHand = 1
}

internal enum HandEyeCalibrationSolverKind
{
    Tsai = 0,
    Park = 1,
    Horaud = 2,
    Andreff = 3,
    Daniilidis = 4
}

internal readonly record struct HandEyeCalibrationParameters(
    HandEyeCalibrationConfigurationKind Configuration,
    HandEyeCalibrationSolverKind Solver,
    string CanonicalMethodName,
    string CalibrationAssetId,
    double[][]? CameraMatrix,
    double[]? DistortionCoeffs);

/// <summary>
/// 双精度 4x4 齐次变换矩阵，存储约定与 <see cref="Matrix4x4"/> 完全一致：
/// 行向量右乘变换 <c>p_target = p_source * matrix</c>，平移位于第 4 行 (M41, M42, M43)，齐次列为 (M14, M24, M34, M44) = (0, 0, 0, 1)。
/// </summary>
internal readonly record struct HandEyeCalibrationPoseMatrix(
    double M11, double M12, double M13, double M14,
    double M21, double M22, double M23, double M24,
    double M31, double M32, double M33, double M34,
    double M41, double M42, double M43, double M44)
{
    public static HandEyeCalibrationPoseMatrix Identity => new(
        1d, 0d, 0d, 0d,
        0d, 1d, 0d, 0d,
        0d, 0d, 1d, 0d,
        0d, 0d, 0d, 1d);

    public static HandEyeCalibrationPoseMatrix FromMatrix4x4(Matrix4x4 m) => new(
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44);

    public static HandEyeCalibrationPoseMatrix FromColumnRotationAndTranslation(double[,] rCol, (double X, double Y, double Z) tCol) => new(
        rCol[0, 0], rCol[1, 0], rCol[2, 0], 0d,
        rCol[0, 1], rCol[1, 1], rCol[2, 1], 0d,
        rCol[0, 2], rCol[1, 2], rCol[2, 2], 0d,
        tCol.X, tCol.Y, tCol.Z, 1d);

    public bool HasAllFiniteElements =>
        double.IsFinite(M11) && double.IsFinite(M12) && double.IsFinite(M13) && double.IsFinite(M14) &&
        double.IsFinite(M21) && double.IsFinite(M22) && double.IsFinite(M23) && double.IsFinite(M24) &&
        double.IsFinite(M31) && double.IsFinite(M32) && double.IsFinite(M33) && double.IsFinite(M34) &&
        double.IsFinite(M41) && double.IsFinite(M42) && double.IsFinite(M43) && double.IsFinite(M44);

    public bool TryToMatrix4x4(out Matrix4x4 matrix)
    {
        if (!HasAllFiniteElements)
        {
            matrix = Matrix4x4.Identity;
            return false;
        }

        var candidate = new Matrix4x4(
            (float)M11, (float)M12, (float)M13, (float)M14,
            (float)M21, (float)M22, (float)M23, (float)M24,
            (float)M31, (float)M32, (float)M33, (float)M34,
            (float)M41, (float)M42, (float)M43, (float)M44);

        if (!float.IsFinite(candidate.M11) || !float.IsFinite(candidate.M12) || !float.IsFinite(candidate.M13) || !float.IsFinite(candidate.M14) ||
            !float.IsFinite(candidate.M21) || !float.IsFinite(candidate.M22) || !float.IsFinite(candidate.M23) || !float.IsFinite(candidate.M24) ||
            !float.IsFinite(candidate.M31) || !float.IsFinite(candidate.M32) || !float.IsFinite(candidate.M33) || !float.IsFinite(candidate.M34) ||
            !float.IsFinite(candidate.M41) || !float.IsFinite(candidate.M42) || !float.IsFinite(candidate.M43) || !float.IsFinite(candidate.M44))
        {
            matrix = Matrix4x4.Identity;
            return false;
        }

        matrix = candidate;
        return true;
    }

    public Matrix4x4 ToMatrix4x4() => new(
        (float)M11, (float)M12, (float)M13, (float)M14,
        (float)M21, (float)M22, (float)M23, (float)M24,
        (float)M31, (float)M32, (float)M33, (float)M34,
        (float)M41, (float)M42, (float)M43, (float)M44);

    public double[,] ExtractColumnRotation()
    {
        return new[,]
        {
            { M11, M21, M31 },
            { M12, M22, M32 },
            { M13, M23, M33 }
        };
    }

    public (double X, double Y, double Z) Translation => (M41, M42, M43);

    public static HandEyeCalibrationPoseMatrix Multiply(in HandEyeCalibrationPoseMatrix a, in HandEyeCalibrationPoseMatrix b) => new(
        a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31 + a.M14 * b.M41,
        a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32 + a.M14 * b.M42,
        a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33 + a.M14 * b.M43,
        a.M11 * b.M14 + a.M12 * b.M24 + a.M13 * b.M34 + a.M14 * b.M44,

        a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31 + a.M24 * b.M41,
        a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32 + a.M24 * b.M42,
        a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33 + a.M24 * b.M43,
        a.M21 * b.M14 + a.M22 * b.M24 + a.M23 * b.M34 + a.M24 * b.M44,

        a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31 + a.M34 * b.M41,
        a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32 + a.M34 * b.M42,
        a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33 + a.M34 * b.M43,
        a.M31 * b.M14 + a.M32 * b.M24 + a.M33 * b.M34 + a.M34 * b.M44,

        a.M41 * b.M11 + a.M42 * b.M21 + a.M43 * b.M31 + a.M44 * b.M41,
        a.M41 * b.M12 + a.M42 * b.M22 + a.M43 * b.M32 + a.M44 * b.M42,
        a.M41 * b.M13 + a.M42 * b.M23 + a.M43 * b.M33 + a.M44 * b.M43,
        a.M41 * b.M14 + a.M42 * b.M24 + a.M43 * b.M34 + a.M44 * b.M44);

    public static HandEyeCalibrationPoseMatrix operator *(in HandEyeCalibrationPoseMatrix left, in HandEyeCalibrationPoseMatrix right) =>
        Multiply(in left, in right);
}

internal readonly record struct HandEyeCalibrationRigidCheckResult(
    bool IsValid,
    double OrthogonalityFrobeniusError,
    double Determinant,
    double PerspectiveColumnMaxError,
    double HomogeneousScaleError,
    string ErrorCode,
    string ErrorMessage);

internal readonly record struct HandEyeCalibrationMotionDiagnostics(
    int PosePairCount,
    int TotalRelativePairs,
    int EffectiveRotationPairCount,
    double MaxRobotRotationDegrees,
    double MaxBoardRotationDegrees,
    double MaxRobotAxisSeparationSin,
    double MaxBoardAxisSeparationSin,
    double MaxRobotAxisSeparationDegrees,
    double MaxBoardAxisSeparationDegrees,
    double RmsRotationAngleMismatchDegrees,
    double MaxRotationAngleMismatchDegrees);

internal readonly record struct HandEyeCalibrationResidualMetrics(
    double MeanTranslationError,
    double RmsTranslationError,
    double MaxTranslationError,
    double MeanRotationErrorDegrees,
    double MaxRotationErrorDegrees,
    double PairwiseMeanTranslationResidual,
    double PairwiseMeanRotationResidualDegrees,
    string Quality);

internal readonly record struct HandEyeCalibrationPureSolveResult(
    bool Success,
    string ErrorCode,
    string ErrorMessage,
    HandEyeCalibrationConfigurationKind Configuration,
    HandEyeCalibrationSolverKind Solver,
    string MatrixConvention,
    HandEyeCalibrationPoseMatrix HandEyeMatrix,
    HandEyeCalibrationPoseMatrix InverseHandEyeMatrix,
    HandEyeCalibrationMotionDiagnostics MotionDiagnostics,
    HandEyeCalibrationResidualMetrics Residuals);

internal static class HandEyeCalibrationCore
{
    public const string DefaultCalibrationType = "eye_in_hand";
    public const string DefaultMethod = "TSAI";

    public const double DefaultOrthogonalityTolerance = 5e-4;
    public const double DefaultDeterminantTolerance = 5e-4;
    public const double DefaultPerspectiveTolerance = 1e-4;
    public const double MinEffectiveRotationDegrees = 1.0;
    public const double MinAxisSeparationDegrees = 3.0;
    public const double MaxAllowedRmsAngleMismatchDegrees = 8.0;
    public const double MaxAllowedPeakAngleMismatchDegrees = 15.0;
    public const double MaxAllowedRmsInterAxisMismatchDegrees = 15.0;

    public const string InvalidParameterErrorCode = "HANDEYE_INVALID_PARAMETER";
    public const string NonFinitePoseErrorCode = "HANDEYE_POSE_NON_FINITE";
    public const string NonHomogeneousRigidErrorCode = "HANDEYE_POSE_NOT_HOMOGENEOUS_RIGID";
    public const string SingularPoseErrorCode = "HANDEYE_POSE_SINGULAR";
    public const string ReflectionPoseErrorCode = "HANDEYE_POSE_REFLECTION";
    public const string NonOrthogonalPoseErrorCode = "HANDEYE_POSE_NON_ORTHOGONAL";
    public const string InsufficientPosesErrorCode = "HANDEYE_INSUFFICIENT_POSES";
    public const string ZeroTranslationTrajectoryErrorCode = "HANDEYE_DEGENERATE_ZERO_TRANSLATION";
    public const string PureTranslationTrajectoryErrorCode = "HANDEYE_DEGENERATE_PURE_TRANSLATION";
    public const string ParallelAxesTrajectoryErrorCode = "HANDEYE_DEGENERATE_PARALLEL_ROTATION_AXES";
    public const string IncompatibleMotionAnglesErrorCode = "HANDEYE_INCOMPATIBLE_MOTION_ANGLES";
    public const string RankDeficientTranslationErrorCode = "HANDEYE_TRANSLATION_RANK_DEFICIENT";
    public const string InvalidSolverOutputErrorCode = "HANDEYE_SOLVER_INVALID_OUTPUT";

    private static readonly int[] AllowedDistortionCoefficientLengths = [0, 4, 5, 8, 12, 14];

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryParseParameters(
        Operator @operator,
        out HandEyeCalibrationParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        parameters = default;
        error = string.Empty;

        if (!TryReadCalibrationTypeParameter(@operator, out var configuration, out error))
        {
            return false;
        }

        if (!TryReadMethodParameter(@operator, out var solver, out var canonicalMethodName, out error))
        {
            return false;
        }

        if (!TryReadOptionalStringParameter(@operator, "CalibrationAssetId", out var assetId, out error))
        {
            return false;
        }

        if (!TryReadOptionalCameraMatrixParameter(@operator, out var cameraMatrix, out error))
        {
            return false;
        }

        if (!TryReadOptionalDistortionCoeffsParameter(@operator, out var distortionCoeffs, out error))
        {
            return false;
        }

        parameters = new HandEyeCalibrationParameters(
            configuration,
            solver,
            canonicalMethodName,
            assetId.Trim(),
            cameraMatrix,
            distortionCoeffs);
        return true;
    }

    public static bool TryReadCalibrationTypeParameter(
        Operator @operator,
        out HandEyeCalibrationConfigurationKind configuration,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        configuration = HandEyeCalibrationConfigurationKind.EyeInHand;
        error = string.Empty;

        var param = FindParameter(@operator, "CalibrationType");
        if (param?.Value == null)
        {
            return true;
        }

        if (param.Value is RobotHandEyeCalibrationType typedEnum)
        {
            if (typedEnum == RobotHandEyeCalibrationType.EyeInHand)
            {
                configuration = HandEyeCalibrationConfigurationKind.EyeInHand;
                return true;
            }

            if (typedEnum == RobotHandEyeCalibrationType.EyeToHand)
            {
                configuration = HandEyeCalibrationConfigurationKind.EyeToHand;
                return true;
            }

            error = $"[{InvalidParameterErrorCode}] CalibrationType must be 'eye_in_hand' or 'eye_to_hand'.";
            return false;
        }

        if (!TryExtractStrictString(param.Value, "CalibrationType", allowNull: true, out var raw, out error))
        {
            return false;
        }

        if (raw == null)
        {
            return true;
        }

        return TryParseCalibrationTypeString(raw, out configuration, out error);
    }

    public static bool TryParseCalibrationTypeString(
        string? raw,
        out HandEyeCalibrationConfigurationKind configuration,
        out string error)
    {
        configuration = HandEyeCalibrationConfigurationKind.EyeInHand;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"[{InvalidParameterErrorCode}] CalibrationType must be 'eye_in_hand' or 'eye_to_hand'.";
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "eye_in_hand":
                configuration = HandEyeCalibrationConfigurationKind.EyeInHand;
                return true;
            case "eye_to_hand":
                configuration = HandEyeCalibrationConfigurationKind.EyeToHand;
                return true;
            default:
                error = $"[{InvalidParameterErrorCode}] CalibrationType must be 'eye_in_hand' or 'eye_to_hand'.";
                return false;
        }
    }

    public static bool TryReadMethodParameter(
        Operator @operator,
        out HandEyeCalibrationSolverKind solver,
        out string canonicalMethodName,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        solver = HandEyeCalibrationSolverKind.Tsai;
        canonicalMethodName = DefaultMethod;
        error = string.Empty;

        var param = FindParameter(@operator, "Method");
        if (param?.Value == null)
        {
            return true;
        }

        if (param.Value is HandEyeCalibrationSolverKind typedKind && Enum.IsDefined(typeof(HandEyeCalibrationSolverKind), typedKind))
        {
            solver = typedKind;
            canonicalMethodName = GetCanonicalMethodName(typedKind);
            return true;
        }

        if (!TryExtractStrictString(param.Value, "Method", allowNull: true, out var raw, out error))
        {
            return false;
        }

        if (raw == null)
        {
            return true;
        }

        return TryParseMethodString(raw, out solver, out canonicalMethodName, out error);
    }

    public static bool TryParseMethodString(
        string? raw,
        out HandEyeCalibrationSolverKind solver,
        out string canonicalMethodName,
        out string error)
    {
        solver = HandEyeCalibrationSolverKind.Tsai;
        canonicalMethodName = DefaultMethod;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"[{InvalidParameterErrorCode}] Method must be TSAI, PARK, HORAUD, ANDREFF or DANIILIDIS.";
            return false;
        }

        switch (raw.Trim().ToUpperInvariant())
        {
            case "TSAI":
                solver = HandEyeCalibrationSolverKind.Tsai;
                canonicalMethodName = "TSAI";
                return true;
            case "PARK":
                solver = HandEyeCalibrationSolverKind.Park;
                canonicalMethodName = "PARK";
                return true;
            case "HORAUD":
                solver = HandEyeCalibrationSolverKind.Horaud;
                canonicalMethodName = "HORAUD";
                return true;
            case "ANDREFF":
                solver = HandEyeCalibrationSolverKind.Andreff;
                canonicalMethodName = "ANDREFF";
                return true;
            case "DANIILIDIS":
                solver = HandEyeCalibrationSolverKind.Daniilidis;
                canonicalMethodName = "DANIILIDIS";
                return true;
            default:
                error = $"[{InvalidParameterErrorCode}] Method must be TSAI, PARK, HORAUD, ANDREFF or DANIILIDIS.";
                return false;
        }
    }

    public static string GetCanonicalMethodName(HandEyeCalibrationSolverKind solver) => solver switch
    {
        HandEyeCalibrationSolverKind.Tsai => "TSAI",
        HandEyeCalibrationSolverKind.Park => "PARK",
        HandEyeCalibrationSolverKind.Horaud => "HORAUD",
        HandEyeCalibrationSolverKind.Andreff => "ANDREFF",
        HandEyeCalibrationSolverKind.Daniilidis => "DANIILIDIS",
        _ => "TSAI"
    };

    public static RobotHandEyeCalibrationType ToRobotCalibrationType(HandEyeCalibrationConfigurationKind configuration) =>
        configuration == HandEyeCalibrationConfigurationKind.EyeToHand
            ? RobotHandEyeCalibrationType.EyeToHand
            : RobotHandEyeCalibrationType.EyeInHand;

    public static HandEyeCalibrationConfigurationKind FromRobotCalibrationType(RobotHandEyeCalibrationType calibrationType) =>
        calibrationType switch
        {
            RobotHandEyeCalibrationType.EyeInHand => HandEyeCalibrationConfigurationKind.EyeInHand,
            RobotHandEyeCalibrationType.EyeToHand => HandEyeCalibrationConfigurationKind.EyeToHand,
            _ => throw new InvalidOperationException($"Unsupported calibration type: {calibrationType}")
        };

    public static bool TryValidateOptionalCameraMatrix(string? raw, out double[][]? cameraMatrix, out string error)
    {
        cameraMatrix = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var trimmed = raw.Trim();
        double[] flatValues;
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (!TryExtractCameraMatrixFromJson(doc.RootElement, out flatValues, out error))
                {
                    return false;
                }
            }
            catch (JsonException ex)
            {
                error = $"[{InvalidParameterErrorCode}] Failed to parse CameraMatrix JSON: {ex.Message}";
                return false;
            }
        }
        else
        {
            if (!TryParseDelimitedDoubleSequence(trimmed, "CameraMatrix", out flatValues, out error))
            {
                return false;
            }
        }

        if (flatValues.Length != 9)
        {
            error = $"[{InvalidParameterErrorCode}] CameraMatrix must contain exactly 9 finite numbers (3x3 matrix), actual count={flatValues.Length}.";
            return false;
        }

        var fx = flatValues[0];
        var fy = flatValues[4];
        if (fx <= 0d || fy <= 0d)
        {
            error = $"[{InvalidParameterErrorCode}] CameraMatrix focal lengths fx/fy must be positive.";
            return false;
        }

        if (Math.Abs(flatValues[6]) > 1e-5 || Math.Abs(flatValues[7]) > 1e-5 || Math.Abs(flatValues[8] - 1d) > 1e-5)
        {
            error = $"[{InvalidParameterErrorCode}] CameraMatrix third row must be [0, 0, 1].";
            return false;
        }

        cameraMatrix =
        [
            [flatValues[0], flatValues[1], flatValues[2]],
            [flatValues[3], flatValues[4], flatValues[5]],
            [flatValues[6], flatValues[7], flatValues[8]]
        ];
        return true;
    }

    public static bool TryValidateOptionalDistortionCoeffs(string? raw, out double[]? distortionCoeffs, out string error)
    {
        distortionCoeffs = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var trimmed = raw.Trim();
        double[] coeffs;
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (!TryExtractDistortionFromJson(doc.RootElement, out coeffs, out error))
                {
                    return false;
                }
            }
            catch (JsonException ex)
            {
                error = $"[{InvalidParameterErrorCode}] Failed to parse DistortionCoeffs JSON: {ex.Message}";
                return false;
            }
        }
        else
        {
            if (!TryParseDelimitedDoubleSequence(trimmed, "DistortionCoeffs", out coeffs, out error))
            {
                return false;
            }
        }

        if (Array.IndexOf(AllowedDistortionCoefficientLengths, coeffs.Length) < 0)
        {
            error = $"[{InvalidParameterErrorCode}] DistortionCoeffs count must be 0, 4, 5, 8, 12 or 14, actual count={coeffs.Length}.";
            return false;
        }

        distortionCoeffs = coeffs;
        return true;
    }

    public static bool TryResolvePoseInputs(
        IReadOnlyDictionary<string, object>? inputs,
        out List<HandEyeCalibrationPoseMatrix> robotPoses,
        out List<HandEyeCalibrationPoseMatrix> boardPoses,
        out string error)
    {
        robotPoses = [];
        boardPoses = [];
        error = string.Empty;

        if (inputs == null)
        {
            error = "RobotPoses and CalibrationBoardPoses are required.";
            return false;
        }

        if (!TryGetSinglePoseInputValue(inputs, "RobotPoses", out var hasRobotKey, out var robotPoseObj, out error))
        {
            return false;
        }

        if (!hasRobotKey || robotPoseObj == null)
        {
            error = "RobotPoses input is required.";
            return false;
        }

        if (!TryParsePoseList(robotPoseObj, out robotPoses, out var robotParseError))
        {
            error = $"Invalid RobotPoses: {robotParseError}";
            return false;
        }

        if (!TryGetSinglePoseInputValue(inputs, "CalibrationBoardPoses", out var hasBoardKey, out var boardPoseObj, out error))
        {
            robotPoses = [];
            return false;
        }

        if (!hasBoardKey || boardPoseObj == null)
        {
            robotPoses = [];
            error = "CalibrationBoardPoses input is required.";
            return false;
        }

        if (!TryParsePoseList(boardPoseObj, out boardPoses, out var boardParseError))
        {
            error = $"Invalid CalibrationBoardPoses: {boardParseError}";
            return false;
        }

        if (robotPoses.Count != boardPoses.Count)
        {
            error = "Robot pose count must match calibration board pose count.";
            return false;
        }

        if (!TryValidateRigidPoseSequence(robotPoses, "RobotPoses", out error))
        {
            return false;
        }

        if (!TryValidateRigidPoseSequence(boardPoses, "CalibrationBoardPoses", out error))
        {
            return false;
        }

        return true;
    }

    public static bool TryParsePoseList(
        object? raw,
        out List<HandEyeCalibrationPoseMatrix> poses,
        out string error)
    {
        poses = [];
        error = string.Empty;

        if (raw == null)
        {
            error = "Pose list input is required.";
            return false;
        }

        if (raw is bool)
        {
            error = "Boolean value is not a valid pose list.";
            return false;
        }

        if (raw is IEnumerable<HandEyeCalibrationPoseMatrix> corePoses)
        {
            foreach (var pose in corePoses)
            {
                if (!pose.HasAllFiniteElements)
                {
                    error = $"[{NonFinitePoseErrorCode}] Pose at index {poses.Count} contains NaN or Infinity.";
                    poses = [];
                    return false;
                }

                poses.Add(pose);
            }

            if (poses.Count == 0)
            {
                error = "Pose list is empty.";
                return false;
            }

            return true;
        }

        if (raw is IEnumerable<Matrix4x4> typedMatrices)
        {
            foreach (var matrix in typedMatrices)
            {
                var pose = HandEyeCalibrationPoseMatrix.FromMatrix4x4(matrix);
                if (!pose.HasAllFiniteElements)
                {
                    error = $"[{NonFinitePoseErrorCode}] Pose at index {poses.Count} contains NaN or Infinity.";
                    poses = [];
                    return false;
                }

                poses.Add(pose);
            }

            if (poses.Count == 0)
            {
                error = "Pose list is empty.";
                return false;
            }

            return true;
        }

        if (raw is JsonElement jsonElement)
        {
            return TryParsePoseListFromJsonElement(jsonElement, out poses, out error);
        }

        if (raw is string jsonText)
        {
            if (string.IsNullOrWhiteSpace(jsonText))
            {
                error = "Pose list JSON string is empty.";
                return false;
            }

            try
            {
                using var document = JsonDocument.Parse(jsonText);
                return TryParsePoseListFromJsonElement(document.RootElement, out poses, out error);
            }
            catch (JsonException ex)
            {
                error = $"Failed to parse pose list JSON: {ex.Message}";
                return false;
            }
        }

        if (raw is IEnumerable enumerable and not IDictionary)
        {
            var index = 0;
            foreach (var item in enumerable)
            {
                if (!TryParsePose(item, out var pose, out var itemError))
                {
                    error = $"Failed to parse pose at index {index}: {itemError}";
                    poses = [];
                    return false;
                }

                poses.Add(pose);
                index++;
            }

            if (poses.Count == 0)
            {
                error = "Pose list is empty.";
                return false;
            }

            return true;
        }

        error = $"Unsupported pose list input type: {raw.GetType().Name}";
        return false;
    }

    public static bool TryParsePose(
        object? raw,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        error = string.Empty;

        if (raw == null)
        {
            error = "Pose input is null.";
            return false;
        }

        if (raw is bool)
        {
            error = "Boolean value is not a valid pose.";
            return false;
        }

        if (raw is HandEyeCalibrationPoseMatrix coreMatrix)
        {
            if (!coreMatrix.HasAllFiniteElements)
            {
                error = $"[{NonFinitePoseErrorCode}] Pose matrix contains NaN or Infinity.";
                return false;
            }

            pose = coreMatrix;
            return true;
        }

        if (raw is Matrix4x4 matrix4x4)
        {
            var converted = HandEyeCalibrationPoseMatrix.FromMatrix4x4(matrix4x4);
            if (!converted.HasAllFiniteElements)
            {
                error = $"[{NonFinitePoseErrorCode}] Pose matrix contains NaN or Infinity.";
                return false;
            }

            pose = converted;
            return true;
        }

        if (raw is CalibrationBundleV2 bundle)
        {
            return TryExtractPoseFromCalibrationBundle(bundle, out pose, out error);
        }

        if (raw is CalibrationTransform3DV2 transform3D)
        {
            return TryExtractPoseFromTransform3D(transform3D.Matrix, out pose, out error);
        }

        if (raw is JsonElement jsonElement)
        {
            return TryParsePoseFromJsonElement(jsonElement, out pose, out error);
        }

        if (raw is string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "Pose string is empty.";
                return false;
            }

            var trimmed = text.Trim();
            if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
            {
                try
                {
                    using var document = JsonDocument.Parse(trimmed);
                    return TryParsePoseFromJsonElement(document.RootElement, out pose, out error);
                }
                catch (JsonException ex)
                {
                    error = $"Failed to parse pose JSON: {ex.Message}";
                    return false;
                }
            }

            if (TryParseDelimitedDoubleSequence(trimmed, "Pose", out var delimitedValues, out error))
            {
                return TryCreatePoseFromFlat16(delimitedValues, out pose, out error);
            }

            return false;
        }

        if (raw is double[,] mat2dDouble)
        {
            return TryCreatePoseFrom2DArray(mat2dDouble, out pose, out error);
        }

        if (raw is float[,] mat2dFloat)
        {
            return TryCreatePoseFrom2DFloatArray(mat2dFloat, out pose, out error);
        }

        if (raw is IDictionary dictionary)
        {
            return TryParsePoseFromDictionary(dictionary, out pose, out error);
        }

        if (TryParsePoseFromGenericDictionary(raw, out var matchedDict, out pose, out error))
        {
            return true;
        }

        if (matchedDict)
        {
            return false;
        }

        if (raw is IEnumerable enumerable)
        {
            return TryParsePoseFromEnumerable(enumerable, out pose, out error);
        }

        error = $"Unsupported pose input type: {raw.GetType().Name}";
        return false;
    }

    public static HandEyeCalibrationRigidCheckResult EvaluateRigidPose(
        in HandEyeCalibrationPoseMatrix pose,
        double orthogonalityTolerance = DefaultOrthogonalityTolerance,
        double determinantTolerance = DefaultDeterminantTolerance,
        double perspectiveTolerance = DefaultPerspectiveTolerance)
    {
        if (!pose.HasAllFiniteElements)
        {
            return new HandEyeCalibrationRigidCheckResult(
                false,
                double.NaN,
                double.NaN,
                double.NaN,
                double.NaN,
                NonFinitePoseErrorCode,
                $"[{NonFinitePoseErrorCode}] Pose matrix contains non-finite values (NaN or Infinity).");
        }

        var perspErr = Math.Max(Math.Abs(pose.M14), Math.Max(Math.Abs(pose.M24), Math.Abs(pose.M34)));
        var scaleErr = Math.Abs(pose.M44 - 1d);
        if (perspErr > perspectiveTolerance || scaleErr > perspectiveTolerance)
        {
            return new HandEyeCalibrationRigidCheckResult(
                false,
                0d,
                0d,
                perspErr,
                scaleErr,
                NonHomogeneousRigidErrorCode,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{NonHomogeneousRigidErrorCode}] Pose violates row-vector SE(3) homogeneous column [0, 0, 0, 1]^T (max|M14..M34|={perspErr:G6}, |M44-1|={scaleErr:G6})."));
        }

        var r00 = pose.M11; var r01 = pose.M12; var r02 = pose.M13;
        var r10 = pose.M21; var r11 = pose.M22; var r12 = pose.M23;
        var r20 = pose.M31; var r21 = pose.M32; var r22 = pose.M33;

        var det =
            r00 * (r11 * r22 - r12 * r21) -
            r01 * (r10 * r22 - r12 * r20) +
            r02 * (r10 * r21 - r11 * r20);

        // E = R^T * R - I
        var e00 = r00 * r00 + r10 * r10 + r20 * r20 - 1d;
        var e01 = r00 * r01 + r10 * r11 + r20 * r21;
        var e02 = r00 * r02 + r10 * r12 + r20 * r22;
        var e11 = r01 * r01 + r11 * r11 + r21 * r21 - 1d;
        var e12 = r01 * r02 + r11 * r12 + r21 * r22;
        var e22 = r02 * r02 + r12 * r12 + r22 * r22 - 1d;

        var frobSq =
            e00 * e00 + e11 * e11 + e22 * e22 +
            2d * (e01 * e01 + e02 * e02 + e12 * e12);
        var orthoErr = Math.Sqrt(Math.Max(0d, frobSq));

        if (!double.IsFinite(det) || !double.IsFinite(orthoErr) || Math.Abs(det) <= 1e-3)
        {
            return new HandEyeCalibrationRigidCheckResult(
                false,
                orthoErr,
                det,
                perspErr,
                scaleErr,
                SingularPoseErrorCode,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{SingularPoseErrorCode}] Pose rotation submatrix is singular or non-invertible (det={det:G6})."));
        }

        if (det < 0d)
        {
            return new HandEyeCalibrationRigidCheckResult(
                false,
                orthoErr,
                det,
                perspErr,
                scaleErr,
                ReflectionPoseErrorCode,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{ReflectionPoseErrorCode}] Pose rotation submatrix is an improper left-handed reflection (det={det:G6} < 0; SE(3) requires det=+1)."));
        }

        if (orthoErr > orthogonalityTolerance || Math.Abs(det - 1d) > determinantTolerance)
        {
            return new HandEyeCalibrationRigidCheckResult(
                false,
                orthoErr,
                det,
                perspErr,
                scaleErr,
                NonOrthogonalPoseErrorCode,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{NonOrthogonalPoseErrorCode}] Pose rotation submatrix violates SO(3) orthogonality (||R^T*R-I||_F={orthoErr:G6}, det={det:G6})."));
        }

        return new HandEyeCalibrationRigidCheckResult(
            true,
            orthoErr,
            det,
            perspErr,
            scaleErr,
            string.Empty,
            string.Empty);
    }

    public static bool TryValidateRigidPose(
        in HandEyeCalibrationPoseMatrix pose,
        out string error,
        double orthogonalityTolerance = DefaultOrthogonalityTolerance,
        double determinantTolerance = DefaultDeterminantTolerance,
        double perspectiveTolerance = DefaultPerspectiveTolerance)
    {
        var check = EvaluateRigidPose(in pose, orthogonalityTolerance, determinantTolerance, perspectiveTolerance);
        error = check.ErrorMessage;
        return check.IsValid;
    }

    public static bool TryValidateRigidPoseSequence(
        IReadOnlyList<HandEyeCalibrationPoseMatrix> poses,
        string sequenceName,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(poses);
        error = string.Empty;

        if (poses.Count == 0)
        {
            error = $"{sequenceName} cannot be empty.";
            return false;
        }

        for (var i = 0; i < poses.Count; i++)
        {
            var check = EvaluateRigidPose(poses[i]);
            if (!check.IsValid)
            {
                error = $"{sequenceName}[{i}] is not a valid SE(3) rigid pose: {check.ErrorMessage}";
                return false;
            }
        }

        return true;
    }

    public static bool TryValidateRigidMatrix4x4Sequence(
        IReadOnlyList<Matrix4x4> poses,
        string sequenceName,
        out List<HandEyeCalibrationPoseMatrix> corePoses,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(poses);
        corePoses = new List<HandEyeCalibrationPoseMatrix>(poses.Count);
        error = string.Empty;

        if (poses.Count == 0)
        {
            error = $"{sequenceName} cannot be empty.";
            return false;
        }

        for (var i = 0; i < poses.Count; i++)
        {
            var converted = HandEyeCalibrationPoseMatrix.FromMatrix4x4(poses[i]);
            var check = EvaluateRigidPose(in converted);
            if (!check.IsValid)
            {
                corePoses = [];
                error = $"{sequenceName}[{i}] is not a valid SE(3) rigid pose: {check.ErrorMessage}";
                return false;
            }

            corePoses.Add(converted);
        }

        return true;
    }

    /// <summary>
    /// 将任意满秩/秩≥2 的 3x3 实矩阵正交投影至特殊正交群 SO(3)，严格保证 <c>R^T * R = I</c> 且 <c>det(R) = +1</c>。
    /// </summary>
    public static double[,] ProjectToSo3(double[,] matrix, out (double Sigma0, double Sigma1, double Sigma2) singularValues)
    {
        ArgumentNullException.ThrowIfNull(matrix);

        // S = M^T * M (3x3 对称半正定矩阵)
        var s = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            for (var c = r; c < 3; c++)
            {
                var sum = 0d;
                for (var k = 0; k < 3; k++)
                {
                    sum += matrix[k, r] * matrix[k, c];
                }

                s[r, c] = sum;
                s[c, r] = sum;
            }
        }

        JacobiEigenSymmetric3x3(s, out var eigenvalues, out var v);

        // 按特征值降序排列奇异值与右奇异向量列
        var order = new[] { 0, 1, 2 };
        Array.Sort(order, (a, b) => eigenvalues[b].CompareTo(eigenvalues[a]));

        var sigmas = new double[3];
        var vSorted = new double[3, 3];
        for (var col = 0; col < 3; col++)
        {
            var srcCol = order[col];
            sigmas[col] = Math.Sqrt(Math.Max(0d, eigenvalues[srcCol]));
            for (var row = 0; row < 3; row++)
            {
                vSorted[row, col] = v[row, srcCol];
            }
        }

        // 确保 V 属于右手系 SO(3) (det(V) = +1)
        if (Determinant3x3(vSorted) < 0d)
        {
            for (var row = 0; row < 3; row++)
            {
                vSorted[row, 2] = -vSorted[row, 2];
            }
        }

        singularValues = (sigmas[0], sigmas[1], sigmas[2]);
        var scaleEps = Math.Max(1e-14, 1e-12 * sigmas[0]);

        var u0 = new double[3];
        if (sigmas[0] > scaleEps)
        {
            MultiplyMatrixColumn(matrix, vSorted, 0, u0);
            if (!TryNormalizeVector3(u0))
            {
                u0[0] = 1d; u0[1] = 0d; u0[2] = 0d;
            }
        }
        else
        {
            u0[0] = 1d; u0[1] = 0d; u0[2] = 0d;
        }

        var u1 = new double[3];
        var hasValidU1 = false;
        if (sigmas[1] > scaleEps)
        {
            MultiplyMatrixColumn(matrix, vSorted, 1, u1);
            var proj0 = Dot3(u0, u1);
            u1[0] -= proj0 * u0[0];
            u1[1] -= proj0 * u0[1];
            u1[2] -= proj0 * u0[2];
            hasValidU1 = TryNormalizeVector3(u1);
        }

        if (!hasValidU1)
        {
            BuildOrthogonalUnitVector(u0, u1);
        }

        // Kabsch-Umeyama SO(3) 定理：当 det(V)=+1 且奇异值降序时，
        // U * diag(1, 1, det(U * V^T)) 恒等于 [u0, u1, u0 x u1]，且严格保证 det(R_hat) = +1。
        var u2 = Cross3(u0, u1);
        TryNormalizeVector3(u2);

        var uRot = new double[3, 3];
        for (var row = 0; row < 3; row++)
        {
            uRot[row, 0] = u0[row];
            uRot[row, 1] = u1[row];
            uRot[row, 2] = u2[row];
        }

        // R_hat = U_rot * V^T
        var rHat = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                rHat[r, c] =
                    uRot[r, 0] * vSorted[c, 0] +
                    uRot[r, 1] * vSorted[c, 1] +
                    uRot[r, 2] * vSorted[c, 2];
            }
        }

        return rHat;
    }

    public static HandEyeCalibrationPoseMatrix NormalizePoseToSe3(in HandEyeCalibrationPoseMatrix pose)
    {
        var rCol = pose.ExtractColumnRotation();
        var rProj = ProjectToSo3(rCol, out _);
        return HandEyeCalibrationPoseMatrix.FromColumnRotationAndTranslation(rProj, pose.Translation);
    }

    public static HandEyeCalibrationPoseMatrix InvertRigidPose(in HandEyeCalibrationPoseMatrix pose)
    {
        var normalized = NormalizePoseToSe3(in pose);
        var invTx = -(normalized.M41 * normalized.M11 + normalized.M42 * normalized.M12 + normalized.M43 * normalized.M13);
        var invTy = -(normalized.M41 * normalized.M21 + normalized.M42 * normalized.M22 + normalized.M43 * normalized.M23);
        var invTz = -(normalized.M41 * normalized.M31 + normalized.M42 * normalized.M32 + normalized.M43 * normalized.M33);

        return new HandEyeCalibrationPoseMatrix(
            normalized.M11, normalized.M21, normalized.M31, 0d,
            normalized.M12, normalized.M22, normalized.M32, 0d,
            normalized.M13, normalized.M23, normalized.M33, 0d,
            invTx, invTy, invTz, 1d);
    }

    public static bool TryAnalyzeTrajectoryMotion(
        IReadOnlyList<HandEyeCalibrationPoseMatrix> baseToToolPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> cameraToTargetPoses,
        HandEyeCalibrationConfigurationKind configuration,
        out HandEyeCalibrationMotionDiagnostics diagnostics,
        out string error) =>
        TryAnalyzeTrajectoryMotionCore(
            baseToToolPoses,
            cameraToTargetPoses,
            configuration,
            out diagnostics,
            out _,
            out error);

    private static bool TryAnalyzeTrajectoryMotionCore(
        IReadOnlyList<HandEyeCalibrationPoseMatrix> baseToToolPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> cameraToTargetPoses,
        HandEyeCalibrationConfigurationKind configuration,
        out HandEyeCalibrationMotionDiagnostics diagnostics,
        out HandEyeCalibrationRelativeMotionPair[] relativePairs,
        out string error)
    {
        diagnostics = default;
        relativePairs = [];
        error = string.Empty;

        if (baseToToolPoses == null || cameraToTargetPoses == null)
        {
            error = "RobotPoses and CalibrationBoardPoses are required.";
            return false;
        }

        if (baseToToolPoses.Count != cameraToTargetPoses.Count)
        {
            error = "Robot pose count must match calibration board pose count.";
            return false;
        }

        if (baseToToolPoses.Count < 3)
        {
            error = $"[{InsufficientPosesErrorCode}] At least 3 pose pairs are required for hand-eye calibration (actual={baseToToolPoses.Count}).";
            return false;
        }

        if (!TryValidateRigidPoseSequence(baseToToolPoses, "RobotPoses", out error) ||
            !TryValidateRigidPoseSequence(cameraToTargetPoses, "CalibrationBoardPoses", out error))
        {
            return false;
        }

        var maxPoseTranslationNorm = 0d;
        for (var i = 0; i < baseToToolPoses.Count; i++)
        {
            var rt = baseToToolPoses[i].Translation;
            var bt = cameraToTargetPoses[i].Translation;
            var rn = Math.Sqrt(rt.X * rt.X + rt.Y * rt.Y + rt.Z * rt.Z);
            var bn = Math.Sqrt(bt.X * bt.X + bt.Y * bt.Y + bt.Z * bt.Z);
            maxPoseTranslationNorm = Math.Max(maxPoseTranslationNorm, Math.Max(rn, bn));
        }

        if (maxPoseTranslationNorm <= 1e-12)
        {
            error = $"[{ZeroTranslationTrajectoryErrorCode}] All robot and calibration board poses have zero translation; physical lever-arm translation cannot be observed.";
            return false;
        }

        BuildCanonicalPairs(
            baseToToolPoses,
            cameraToTargetPoses,
            configuration,
            out relativePairs);

        var minRotRad = DegreesToRadians(MinEffectiveRotationDegrees);
        var minAxisSin = Math.Sin(DegreesToRadians(MinAxisSeparationDegrees));

        var robotAxes = new HandEyeCalibrationVec3[relativePairs.Length];
        var boardAxes = new HandEyeCalibrationVec3[relativePairs.Length];
        var robotAxisCount = 0;
        var boardAxisCount = 0;
        var maxRobotRotDeg = 0d;
        var maxBoardRotDeg = 0d;
        var sqMismatchSum = 0d;
        var maxMismatchDeg = 0d;

        for (var i = 0; i < relativePairs.Length; i++)
        {
            ref readonly var pair = ref relativePairs[i];
            var thetaADeg = RadiansToDegrees(pair.AngleARad);
            var thetaBDeg = RadiansToDegrees(pair.AngleBRad);
            maxRobotRotDeg = Math.Max(maxRobotRotDeg, thetaADeg);
            maxBoardRotDeg = Math.Max(maxBoardRotDeg, thetaBDeg);

            var diffDeg = Math.Abs(thetaADeg - thetaBDeg);
            sqMismatchSum += diffDeg * diffDeg;
            maxMismatchDeg = Math.Max(maxMismatchDeg, diffDeg);

            if (pair.AngleARad >= minRotRad)
            {
                robotAxes[robotAxisCount++] = pair.AxisA;
            }

            if (pair.AngleBRad >= minRotRad)
            {
                boardAxes[boardAxisCount++] = pair.AxisB;
            }
        }

        var rmsMismatchDeg = relativePairs.Length > 0
            ? Math.Sqrt(sqMismatchSum / relativePairs.Length)
            : 0d;

        var maxRobotAxisSin = ComputeMaxAxisCrossNorm(robotAxes.AsSpan(0, robotAxisCount));
        var maxBoardAxisSin = ComputeMaxAxisCrossNorm(boardAxes.AsSpan(0, boardAxisCount));
        var maxRobotAxisDeg = RadiansToDegrees(Math.Asin(Math.Clamp(maxRobotAxisSin, 0d, 1d)));
        var maxBoardAxisDeg = RadiansToDegrees(Math.Asin(Math.Clamp(maxBoardAxisSin, 0d, 1d)));

        diagnostics = new HandEyeCalibrationMotionDiagnostics(
            PosePairCount: baseToToolPoses.Count,
            TotalRelativePairs: relativePairs.Length,
            EffectiveRotationPairCount: Math.Min(robotAxisCount, boardAxisCount),
            MaxRobotRotationDegrees: maxRobotRotDeg,
            MaxBoardRotationDegrees: maxBoardRotDeg,
            MaxRobotAxisSeparationSin: maxRobotAxisSin,
            MaxBoardAxisSeparationSin: maxBoardAxisSin,
            MaxRobotAxisSeparationDegrees: maxRobotAxisDeg,
            MaxBoardAxisSeparationDegrees: maxBoardAxisDeg,
            RmsRotationAngleMismatchDegrees: rmsMismatchDeg,
            MaxRotationAngleMismatchDegrees: maxMismatchDeg);

        if (robotAxisCount < 2 || boardAxisCount < 2)
        {
            error = string.Create(
                CultureInfo.InvariantCulture,
                $"[{PureTranslationTrajectoryErrorCode}] Degenerate pure-translation or near-zero-rotation trajectory: AX=XB requires at least two relative motions with rotation >= {MinEffectiveRotationDegrees:F1} deg (maxRobotRot={maxRobotRotDeg:F2} deg, maxBoardRot={maxBoardRotDeg:F2} deg).");
            return false;
        }

        if (maxRobotAxisSin < minAxisSin || maxBoardAxisSin < minAxisSin)
        {
            error = string.Create(
                CultureInfo.InvariantCulture,
                $"[{ParallelAxesTrajectoryErrorCode}] Degenerate single-axis or parallel-axis rotation trajectory: AX=XB requires rotations around at least two non-parallel axes separated by >= {MinAxisSeparationDegrees:F1} deg (robotAxisSep={maxRobotAxisDeg:F2} deg, boardAxisSep={maxBoardAxisDeg:F2} deg).");
            return false;
        }

        var rmsInterAxisMismatchDeg = ComputeRmsInterAxisAngleMismatchDegrees(relativePairs);
        if (rmsMismatchDeg > MaxAllowedRmsAngleMismatchDegrees ||
            maxMismatchDeg > MaxAllowedPeakAngleMismatchDegrees ||
            rmsInterAxisMismatchDeg > MaxAllowedRmsInterAxisMismatchDegrees)
        {
            error = string.Create(
                CultureInfo.InvariantCulture,
                $"[{IncompatibleMotionAnglesErrorCode}] Robot and calibration board relative motions violate AX=XB SO(3) conjugacy invariance (rmsAngleMismatch={rmsMismatchDeg:F2} deg, maxAngleMismatch={maxMismatchDeg:F2} deg, rmsInterAxisMismatch={rmsInterAxisMismatchDeg:F2} deg).");
            return false;
        }

        return true;
    }

    /// <summary>
    /// 纯托管双精度 <c>AX = XB</c> 求解器（支持 Park 李群对数 SVD 法与 Tsai 修正罗德里格斯两步法），零 OpenCV 依赖。
    /// </summary>
    public static HandEyeCalibrationPureSolveResult SolvePure(
        IReadOnlyList<HandEyeCalibrationPoseMatrix> baseToToolPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> cameraToTargetPoses,
        HandEyeCalibrationConfigurationKind configuration,
        HandEyeCalibrationSolverKind solver = HandEyeCalibrationSolverKind.Park)
    {
        var convention = configuration == HandEyeCalibrationConfigurationKind.EyeInHand
            ? HandEyeCalibrationSolver.EyeInHandMatrixConvention
            : HandEyeCalibrationSolver.EyeToHandMatrixConvention;

        if (!TryAnalyzeTrajectoryMotionCore(
                baseToToolPoses,
                cameraToTargetPoses,
                configuration,
                out var motionDiagnostics,
                out var relativePairs,
                out var motionError))
        {
            return new HandEyeCalibrationPureSolveResult(
                false,
                ExtractLeadingErrorCode(motionError, InsufficientPosesErrorCode),
                motionError,
                configuration,
                solver,
                convention,
                HandEyeCalibrationPoseMatrix.Identity,
                HandEyeCalibrationPoseMatrix.Identity,
                motionDiagnostics,
                default);
        }

        double[,]? rX;
        if (solver == HandEyeCalibrationSolverKind.Tsai)
        {
            if (!TrySolveRotationTsai(relativePairs, out rX))
            {
                // Tsai 在真实手眼旋转角接近 180° 时存在 Rodrigues 正切奇异，自动回退 Park 李群对数 SVD
                if (!TrySolveRotationPark(relativePairs, out rX))
                {
                    return FailureSolveResult(
                        ParallelAxesTrajectoryErrorCode,
                        $"[{ParallelAxesTrajectoryErrorCode}] Rotational AX=XB system is rank-deficient.",
                        configuration,
                        solver,
                        convention,
                        motionDiagnostics);
                }
            }
        }
        else
        {
            if (!TrySolveRotationPark(relativePairs, out rX))
            {
                return FailureSolveResult(
                    ParallelAxesTrajectoryErrorCode,
                    $"[{ParallelAxesTrajectoryErrorCode}] Rotational AX=XB system is rank-deficient.",
                    configuration,
                    solver,
                    convention,
                    motionDiagnostics);
            }
        }

        // 确保 R_X 严格落在 SO(3) 流形上 (det(R_X) = +1)
        var rXProjected = ProjectToSo3(rX!, out _);

        if (!TrySolveTranslationLeastSquares(relativePairs, rXProjected, out var tX))
        {
            return FailureSolveResult(
                RankDeficientTranslationErrorCode,
                $"[{RankDeficientTranslationErrorCode}] Translational linear system (R_A - I) * t_X = R_X * t_B - t_A is rank-deficient.",
                configuration,
                solver,
                convention,
                motionDiagnostics);
        }

        var handEye = HandEyeCalibrationPoseMatrix.FromColumnRotationAndTranslation(rXProjected, tX);
        if (!TryValidateRigidPose(in handEye, out var postError))
        {
            return FailureSolveResult(
                InvalidSolverOutputErrorCode,
                $"[{InvalidSolverOutputErrorCode}] Solved hand-eye matrix failed SE(3) verification: {postError}",
                configuration,
                solver,
                convention,
                motionDiagnostics);
        }

        var inverseHandEye = InvertRigidPose(in handEye);
        var residuals = EvaluateResidualsCore(baseToToolPoses, cameraToTargetPoses, in handEye, configuration, relativePairs);

        return new HandEyeCalibrationPureSolveResult(
            true,
            string.Empty,
            string.Empty,
            configuration,
            solver,
            convention,
            handEye,
            inverseHandEye,
            motionDiagnostics,
            residuals);
    }

    public static HandEyeCalibrationResidualMetrics EvaluateResiduals(
        IReadOnlyList<HandEyeCalibrationPoseMatrix> baseToToolPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> cameraToTargetPoses,
        in HandEyeCalibrationPoseMatrix handEyeMatrix,
        HandEyeCalibrationConfigurationKind configuration)
    {
        ArgumentNullException.ThrowIfNull(baseToToolPoses);
        ArgumentNullException.ThrowIfNull(cameraToTargetPoses);
        return EvaluateResidualsCore(baseToToolPoses, cameraToTargetPoses, in handEyeMatrix, configuration, prebuiltPairs: null);
    }

    private static HandEyeCalibrationResidualMetrics EvaluateResidualsCore(
        IReadOnlyList<HandEyeCalibrationPoseMatrix> baseToToolPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> cameraToTargetPoses,
        in HandEyeCalibrationPoseMatrix handEyeMatrix,
        HandEyeCalibrationConfigurationKind configuration,
        HandEyeCalibrationRelativeMotionPair[]? prebuiltPairs)
    {
        var count = Math.Min(baseToToolPoses.Count, cameraToTargetPoses.Count);
        if (count == 0)
        {
            return new HandEyeCalibrationResidualMetrics(0d, 0d, 0d, 0d, 0d, 0d, 0d, "unknown");
        }

        var normalizedX = NormalizePoseToSe3(in handEyeMatrix);
        var referencePoses = new HandEyeCalibrationPoseMatrix[count];
        var sumTx = 0d;
        var sumTy = 0d;
        var sumTz = 0d;
        var sumRotCol = new double[3, 3];

        for (var i = 0; i < count; i++)
        {
            var targetToCamera = InvertRigidPose(cameraToTargetPoses[i]);
            HandEyeCalibrationPoseMatrix reference;
            if (configuration == HandEyeCalibrationConfigurationKind.EyeInHand)
            {
                var toolToBase = InvertRigidPose(baseToToolPoses[i]);
                reference = targetToCamera * normalizedX * toolToBase;
            }
            else
            {
                var baseToTool = NormalizePoseToSe3(baseToToolPoses[i]);
                reference = targetToCamera * normalizedX * baseToTool;
            }

            referencePoses[i] = reference;
            sumTx += reference.M41;
            sumTy += reference.M42;
            sumTz += reference.M43;

            var rCol = reference.ExtractColumnRotation();
            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    sumRotCol[r, c] += rCol[r, c];
                }
            }
        }

        var meanTx = sumTx / count;
        var meanTy = sumTy / count;
        var meanTz = sumTz / count;
        var meanRotCol = ProjectToSo3(sumRotCol, out _);

        var sumTransErr = 0d;
        var sumSqTransErr = 0d;
        var maxTransErr = 0d;
        var sumRotErrDeg = 0d;
        var maxRotErrDeg = 0d;

        for (var i = 0; i < count; i++)
        {
            var dx = referencePoses[i].M41 - meanTx;
            var dy = referencePoses[i].M42 - meanTy;
            var dz = referencePoses[i].M43 - meanTz;
            var transErr = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            sumTransErr += transErr;
            sumSqTransErr += transErr * transErr;
            maxTransErr = Math.Max(maxTransErr, transErr);

            var rCol = referencePoses[i].ExtractColumnRotation();
            var rotErrDeg = GeodesicRotationDistanceDegrees(rCol, meanRotCol);
            sumRotErrDeg += rotErrDeg;
            maxRotErrDeg = Math.Max(maxRotErrDeg, rotErrDeg);
        }

        var meanTransErr = sumTransErr / count;
        var rmsTransErr = Math.Sqrt(sumSqTransErr / count);
        var meanRotErrDeg = sumRotErrDeg / count;

        // 同时评估成对 AX = XB 残差
        var pairs = prebuiltPairs;
        if (pairs is null)
        {
            BuildCanonicalPairs(baseToToolPoses, cameraToTargetPoses, configuration, out pairs);
        }

        var rXCol = normalizedX.ExtractColumnRotation();
        var tXCol = normalizedX.Translation;
        var pairTransSum = 0d;
        var pairRotSumDeg = 0d;

        for (var i = 0; i < pairs.Length; i++)
        {
            ref readonly var pair = ref pairs[i];
            var rArX = Multiply3x3(pair.RotA, rXCol);
            var rXrB = Multiply3x3(rXCol, pair.RotB);
            pairRotSumDeg += GeodesicRotationDistanceDegrees(rArX, rXrB);

            // (R_A * t_X + t_A) - (R_X * t_B + t_X)
            var lhs = ApplyRotationPlusTranslation(pair.RotA, tXCol, pair.TransA);
            var rhs = ApplyRotationPlusTranslation(rXCol, pair.TransB, tXCol);
            var ex = lhs.X - rhs.X;
            var ey = lhs.Y - rhs.Y;
            var ez = lhs.Z - rhs.Z;
            pairTransSum += Math.Sqrt(ex * ex + ey * ey + ez * ez);
        }

        var pairCount = Math.Max(1, pairs.Length);
        var quality = ClassifyQuality(meanTransErr, maxTransErr, meanRotErrDeg);

        return new HandEyeCalibrationResidualMetrics(
            MeanTranslationError: meanTransErr,
            RmsTranslationError: rmsTransErr,
            MaxTranslationError: maxTransErr,
            MeanRotationErrorDegrees: meanRotErrDeg,
            MaxRotationErrorDegrees: maxRotErrDeg,
            PairwiseMeanTranslationResidual: pairs.Length > 0 ? pairTransSum / pairCount : 0d,
            PairwiseMeanRotationResidualDegrees: pairs.Length > 0 ? pairRotSumDeg / pairCount : 0d,
            Quality: quality);
    }

    public static double GeodesicRotationDistanceDegrees(
        in HandEyeCalibrationPoseMatrix left,
        in HandEyeCalibrationPoseMatrix right) =>
        GeodesicRotationDistanceDegrees(left.ExtractColumnRotation(), right.ExtractColumnRotation());

    public static double GeodesicRotationDistanceDegrees(double[,] rLeft, double[,] rRight)
    {
        // R_diff = R_left^T * R_right
        var rDiff = MultiplyTransposeLeft3x3(rLeft, rRight);
        ExtractRotationAxisAngle(rDiff, out var angleRad, out _, out _);
        return RadiansToDegrees(angleRad);
    }

    private readonly record struct HandEyeCalibrationVec3(double X, double Y, double Z);

    private readonly record struct HandEyeCalibrationRelativeMotionPair(
        double[,] RotA,
        (double X, double Y, double Z) TransA,
        double[,] RotB,
        (double X, double Y, double Z) TransB,
        double AngleARad,
        HandEyeCalibrationVec3 AxisA,
        HandEyeCalibrationVec3 LogA,
        double AngleBRad,
        HandEyeCalibrationVec3 AxisB,
        HandEyeCalibrationVec3 LogB);

    private static void BuildCanonicalPairs(
        IReadOnlyList<HandEyeCalibrationPoseMatrix> baseToToolPoses,
        IReadOnlyList<HandEyeCalibrationPoseMatrix> cameraToTargetPoses,
        HandEyeCalibrationConfigurationKind configuration,
        out HandEyeCalibrationRelativeMotionPair[] pairs)
    {
        var n = Math.Min(baseToToolPoses.Count, cameraToTargetPoses.Count);
        if (n < 2)
        {
            pairs = [];
            return;
        }

        var gCol = new (double[,] R, (double X, double Y, double Z) T)[n];
        var gInv = new (double[,] R, (double X, double Y, double Z) T)[n];
        var cCol = new (double[,] R, (double X, double Y, double Z) T)[n];
        var cInv = new (double[,] R, (double X, double Y, double Z) T)[n];

        for (var i = 0; i < n; i++)
        {
            var gPose = configuration == HandEyeCalibrationConfigurationKind.EyeInHand
                ? InvertRigidPose(baseToToolPoses[i])
                : NormalizePoseToSe3(baseToToolPoses[i]);
            var cPose = InvertRigidPose(cameraToTargetPoses[i]);

            gCol[i] = (gPose.ExtractColumnRotation(), gPose.Translation);
            gInv[i] = InvertColumnSe3(gCol[i].R, gCol[i].T);
            cCol[i] = (cPose.ExtractColumnRotation(), cPose.Translation);
            cInv[i] = InvertColumnSe3(cCol[i].R, cCol[i].T);
        }

        pairs = new HandEyeCalibrationRelativeMotionPair[n * (n - 1) / 2];
        var writeIdx = 0;
        for (var i = 0; i < n; i++)
        {
            var gI = gCol[i];
            var cInvI = cInv[i];
            for (var j = i + 1; j < n; j++)
            {
                // A_ij = G_j^{-1} * G_i
                var gInvJ = gInv[j];
                var a = MultiplyColumnSe3(gInvJ.R, gInvJ.T, gI.R, gI.T);

                // B_ij = C_j * C_i^{-1}
                var cJ = cCol[j];
                var b = MultiplyColumnSe3(cJ.R, cJ.T, cInvI.R, cInvI.T);

                ExtractRotationAxisAngle(a.R, out var angleA, out var axisA, out var logA);
                ExtractRotationAxisAngle(b.R, out var angleB, out var axisB, out var logB);

                pairs[writeIdx++] = new HandEyeCalibrationRelativeMotionPair(
                    a.R, a.T, b.R, b.T,
                    angleA, axisA, logA,
                    angleB, axisB, logB);
            }
        }
    }

    private static bool TrySolveRotationPark(
        ReadOnlySpan<HandEyeCalibrationRelativeMotionPair> pairs,
        out double[,]? rX)
    {
        rX = null;
        var minRad = DegreesToRadians(MinEffectiveRotationDegrees);
        var safeMaxRad = DegreesToRadians(172.0);
        var minAxisSin = Math.Sin(DegreesToRadians(MinAxisSeparationDegrees));

        // 优先选用远离 180° 分支割线的有效运动对，避免 ±π 对数符号翻转
        var safeAxesA = new HandEyeCalibrationVec3[pairs.Length];
        var safeAxesB = new HandEyeCalibrationVec3[pairs.Length];
        var safeIndices = new int[pairs.Length];
        var safeCount = 0;

        for (var i = 0; i < pairs.Length; i++)
        {
            ref readonly var p = ref pairs[i];
            if (p.AngleARad >= minRad && p.AngleBRad >= minRad && p.AngleARad <= safeMaxRad && p.AngleBRad <= safeMaxRad)
            {
                safeAxesA[safeCount] = p.AxisA;
                safeAxesB[safeCount] = p.AxisB;
                safeIndices[safeCount] = i;
                safeCount++;
            }
        }

        var useAllAboveMin = safeCount < 2 ||
                             ComputeMaxAxisCrossNorm(safeAxesA.AsSpan(0, safeCount)) < minAxisSin ||
                             ComputeMaxAxisCrossNorm(safeAxesB.AsSpan(0, safeCount)) < minAxisSin;

        // K = sum_k alpha_k * beta_k^T
        var kMat = new double[3, 3];
        var usedCount = 0;
        if (!useAllAboveMin)
        {
            usedCount = safeCount;
            for (var idx = 0; idx < safeCount; idx++)
            {
                ref readonly var pair = ref pairs[safeIndices[idx]];
                AccumulateOuterProduct3x3(pair.LogA, pair.LogB, kMat);
            }
        }
        else
        {
            for (var i = 0; i < pairs.Length; i++)
            {
                ref readonly var pair = ref pairs[i];
                if (pair.AngleARad >= minRad && pair.AngleBRad >= minRad)
                {
                    usedCount++;
                    AccumulateOuterProduct3x3(pair.LogA, pair.LogB, kMat);
                }
            }
        }

        if (usedCount < 2)
        {
            return false;
        }

        var projected = ProjectToSo3(kMat, out var sigmas);
        if (sigmas.Sigma0 <= 1e-12 || sigmas.Sigma1 <= 1e-9 * sigmas.Sigma0)
        {
            return false;
        }

        rX = projected;
        return true;
    }

    private static void AccumulateOuterProduct3x3(
        HandEyeCalibrationVec3 a,
        HandEyeCalibrationVec3 b,
        double[,] target)
    {
        target[0, 0] += a.X * b.X;
        target[0, 1] += a.X * b.Y;
        target[0, 2] += a.X * b.Z;
        target[1, 0] += a.Y * b.X;
        target[1, 1] += a.Y * b.Y;
        target[1, 2] += a.Y * b.Z;
        target[2, 0] += a.Z * b.X;
        target[2, 1] += a.Z * b.Y;
        target[2, 2] += a.Z * b.Z;
    }

    private static bool TrySolveRotationTsai(
        ReadOnlySpan<HandEyeCalibrationRelativeMotionPair> pairs,
        out double[,]? rX)
    {
        rX = null;
        var minRad = DegreesToRadians(MinEffectiveRotationDegrees);
        var safeMaxRad = DegreesToRadians(172.0);

        // [p_A + p_B]_x * p'_X = p_B - p_A
        var normal = new double[3, 3];
        var rhs = new double[3];
        var selectedCount = 0;

        for (var i = 0; i < pairs.Length; i++)
        {
            ref readonly var pair = ref pairs[i];
            if (pair.AngleARad < minRad || pair.AngleBRad < minRad ||
                pair.AngleARad > safeMaxRad || pair.AngleBRad > safeMaxRad)
            {
                continue;
            }

            selectedCount++;
            var sA = 2d * Math.Sin(0.5 * pair.AngleARad);
            var sB = 2d * Math.Sin(0.5 * pair.AngleBRad);

            var pAx = sA * pair.AxisA.X;
            var pAy = sA * pair.AxisA.Y;
            var pAz = sA * pair.AxisA.Z;

            var pBx = sB * pair.AxisB.X;
            var pBy = sB * pair.AxisB.Y;
            var pBz = sB * pair.AxisB.Z;

            var sx = pAx + pBx;
            var sy = pAy + pBy;
            var sz = pAz + pBz;

            AccumulateNormalEquations3x3(
                0d, -sz, sy,
                sz, 0d, -sx,
                -sy, sx, 0d,
                pBx - pAx, pBy - pAy, pBz - pAz,
                normal,
                rhs);
        }

        if (selectedCount < 2)
        {
            return false;
        }

        if (!TrySolveLinear3x3(normal, rhs, out var pPrime))
        {
            return false;
        }

        var normSq = pPrime.X * pPrime.X + pPrime.Y * pPrime.Y + pPrime.Z * pPrime.Z;
        if (!double.IsFinite(normSq) || normSq > 1e8)
        {
            return false;
        }

        var scale = 2d / Math.Sqrt(1d + normSq);
        var px = scale * pPrime.X;
        var py = scale * pPrime.Y;
        var pz = scale * pPrime.Z;
        var pNormSq = px * px + py * py + pz * pz;
        var alpha = Math.Sqrt(Math.Max(0d, 4d - pNormSq));

        var rawRot = new double[3, 3];
        var diagBase = 1d - 0.5 * pNormSq;
        rawRot[0, 0] = diagBase + 0.5 * px * px;
        rawRot[0, 1] = 0.5 * (px * py - alpha * pz);
        rawRot[0, 2] = 0.5 * (px * pz + alpha * py);

        rawRot[1, 0] = 0.5 * (py * px + alpha * pz);
        rawRot[1, 1] = diagBase + 0.5 * py * py;
        rawRot[1, 2] = 0.5 * (py * pz - alpha * px);

        rawRot[2, 0] = 0.5 * (pz * px - alpha * py);
        rawRot[2, 1] = 0.5 * (pz * py + alpha * px);
        rawRot[2, 2] = diagBase + 0.5 * pz * pz;

        rX = ProjectToSo3(rawRot, out _);
        return true;
    }

    private static bool TrySolveTranslationLeastSquares(
        ReadOnlySpan<HandEyeCalibrationRelativeMotionPair> pairs,
        double[,] rX,
        out (double X, double Y, double Z) tX)
    {
        var normal = new double[3, 3];
        var rhs = new double[3];

        for (var i = 0; i < pairs.Length; i++)
        {
            ref readonly var pair = ref pairs[i];
            var rXtB = ApplyRotation(rX, pair.TransB);
            AccumulateNormalEquations3x3(
                pair.RotA[0, 0] - 1d, pair.RotA[0, 1], pair.RotA[0, 2],
                pair.RotA[1, 0], pair.RotA[1, 1] - 1d, pair.RotA[1, 2],
                pair.RotA[2, 0], pair.RotA[2, 1], pair.RotA[2, 2] - 1d,
                rXtB.X - pair.TransA.X,
                rXtB.Y - pair.TransA.Y,
                rXtB.Z - pair.TransA.Z,
                normal,
                rhs);
        }

        return TrySolveLinear3x3(normal, rhs, out tX);
    }

    private static void AccumulateNormalEquations3x3(
        double a00, double a01, double a02,
        double a10, double a11, double a12,
        double a20, double a21, double a22,
        double b0, double b1, double b2,
        double[,] normal,
        double[] rhs)
    {
        normal[0, 0] += a00 * a00 + a10 * a10 + a20 * a20;
        normal[0, 1] += a00 * a01 + a10 * a11 + a20 * a21;
        normal[0, 2] += a00 * a02 + a10 * a12 + a20 * a22;

        normal[1, 0] += a01 * a00 + a11 * a10 + a21 * a20;
        normal[1, 1] += a01 * a01 + a11 * a11 + a21 * a21;
        normal[1, 2] += a01 * a02 + a11 * a12 + a21 * a22;

        normal[2, 0] += a02 * a00 + a12 * a10 + a22 * a20;
        normal[2, 1] += a02 * a01 + a12 * a11 + a22 * a21;
        normal[2, 2] += a02 * a02 + a12 * a12 + a22 * a22;

        rhs[0] += a00 * b0 + a10 * b1 + a20 * b2;
        rhs[1] += a01 * b0 + a11 * b1 + a21 * b2;
        rhs[2] += a02 * b0 + a12 * b1 + a22 * b2;
    }

    private static bool TrySolveLinear3x3(double[,] matrix, double[] rhs, out (double X, double Y, double Z) solution)
    {
        solution = default;
        var a = new double[3, 4];
        var frobSq = 0d;

        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                a[r, c] = matrix[r, c];
                frobSq += matrix[r, c] * matrix[r, c];
            }

            a[r, 3] = rhs[r];
        }

        var matrixScale = Math.Sqrt(frobSq);
        if (!double.IsFinite(matrixScale) || matrixScale <= 1e-15)
        {
            return false;
        }

        var pivotFloor = Math.Max(1e-13, 1e-10 * matrixScale);

        for (var col = 0; col < 3; col++)
        {
            var pivotRow = col;
            var maxAbs = Math.Abs(a[col, col]);
            for (var r = col + 1; r < 3; r++)
            {
                var absVal = Math.Abs(a[r, col]);
                if (absVal > maxAbs)
                {
                    maxAbs = absVal;
                    pivotRow = r;
                }
            }

            if (!double.IsFinite(maxAbs) || maxAbs <= pivotFloor)
            {
                return false;
            }

            if (pivotRow != col)
            {
                for (var c = col; c < 4; c++)
                {
                    (a[col, c], a[pivotRow, c]) = (a[pivotRow, c], a[col, c]);
                }
            }

            var pivot = a[col, col];
            for (var r = col + 1; r < 3; r++)
            {
                var factor = a[r, col] / pivot;
                a[r, col] = 0d;
                for (var c = col + 1; c < 4; c++)
                {
                    a[r, c] -= factor * a[col, c];
                }
            }
        }

        var x = new double[3];
        for (var r = 2; r >= 0; r--)
        {
            var sum = a[r, 3];
            for (var c = r + 1; c < 3; c++)
            {
                sum -= a[r, c] * x[c];
            }

            x[r] = sum / a[r, r];
            if (!double.IsFinite(x[r]))
            {
                return false;
            }
        }

        solution = (x[0], x[1], x[2]);
        return true;
    }

    private static void ExtractRotationAxisAngle(
        double[,] r,
        out double angleRad,
        out HandEyeCalibrationVec3 unitAxis,
        out HandEyeCalibrationVec3 logVec)
    {
        var vx = 0.5 * (r[2, 1] - r[1, 2]);
        var vy = 0.5 * (r[0, 2] - r[2, 0]);
        var vz = 0.5 * (r[1, 0] - r[0, 1]);
        var sinNorm = Math.Sqrt(vx * vx + vy * vy + vz * vz);
        var cosTheta = Math.Clamp(0.5 * (r[0, 0] + r[1, 1] + r[2, 2] - 1d), -1d, 1d);
        angleRad = Math.Atan2(sinNorm, cosTheta);

        if (angleRad < 1e-12)
        {
            angleRad = 0d;
            unitAxis = new HandEyeCalibrationVec3(0d, 0d, 1d);
            logVec = new HandEyeCalibrationVec3(0d, 0d, 0d);
            return;
        }

        if (sinNorm > 1e-6)
        {
            var invSin = 1d / sinNorm;
            var ux = vx * invSin;
            var uy = vy * invSin;
            var uz = vz * invSin;
            unitAxis = new HandEyeCalibrationVec3(ux, uy, uz);
            logVec = new HandEyeCalibrationVec3(angleRad * ux, angleRad * uy, angleRad * uz);
            return;
        }

        // 近 180° (sin(theta) -> 0, cos(theta) -> -1)：从 B = 0.5 * (R + R^T) - cos(theta) * I 无分配提取主轴列
        var bestX = 0d;
        var bestY = 0d;
        var bestZ = 0d;
        var bestNormSq = -1d;
        for (var col = 0; col < 3; col++)
        {
            var bx = 0.5 * (r[0, col] + r[col, 0]) - (col == 0 ? cosTheta : 0d);
            var by = 0.5 * (r[1, col] + r[col, 1]) - (col == 1 ? cosTheta : 0d);
            var bz = 0.5 * (r[2, col] + r[col, 2]) - (col == 2 ? cosTheta : 0d);
            var nSq = bx * bx + by * by + bz * bz;
            if (nSq > bestNormSq)
            {
                bestNormSq = nSq;
                bestX = bx;
                bestY = by;
                bestZ = bz;
            }
        }

        var bestNorm = Math.Sqrt(bestNormSq);
        double ax;
        double ay;
        double az;
        if (!double.IsFinite(bestNorm) || bestNorm <= 1e-15)
        {
            ax = 1d;
            ay = 0d;
            az = 0d;
        }
        else
        {
            ax = bestX / bestNorm;
            ay = bestY / bestNorm;
            az = bestZ / bestNorm;
        }

        if (sinNorm > 0d && (vx * ax + vy * ay + vz * az) < 0d)
        {
            ax = -ax;
            ay = -ay;
            az = -az;
        }

        unitAxis = new HandEyeCalibrationVec3(ax, ay, az);
        logVec = new HandEyeCalibrationVec3(angleRad * ax, angleRad * ay, angleRad * az);
    }

    private const int ExactPairwiseAxisLimit = 64;

    private static double ComputeRmsInterAxisAngleMismatchDegrees(ReadOnlySpan<HandEyeCalibrationRelativeMotionPair> pairs)
    {
        var minRad = DegreesToRadians(3.0);
        var maxRad = DegreesToRadians(170.0);
        var activeIndices = new int[pairs.Length];
        var activeCount = 0;

        for (var i = 0; i < pairs.Length; i++)
        {
            ref readonly var p = ref pairs[i];
            if (p.AngleARad >= minRad && p.AngleARad <= maxRad &&
                p.AngleBRad >= minRad && p.AngleBRad <= maxRad)
            {
                activeIndices[activeCount++] = i;
            }
        }

        if (activeCount < 2)
        {
            return 0d;
        }

        if (activeCount <= ExactPairwiseAxisLimit)
        {
            var sqSum = 0d;
            var count = 0;
            for (var i = 0; i < activeCount; i++)
            {
                ref readonly var pi = ref pairs[activeIndices[i]];
                for (var j = i + 1; j < activeCount; j++)
                {
                    ref readonly var pj = ref pairs[activeIndices[j]];
                    var diff = ComputeInterAxisMismatchDegrees(in pi, in pj);
                    sqSum += diff * diff;
                    count++;
                }
            }

            return count > 0 ? Math.Sqrt(sqSum / count) : 0d;
        }

        // 大样本轨迹（M > 64）采用 O(1) 均匀步长网格抽样 + O(M) 双正交基准锚点全覆盖扫描，避免 O(N^4) 四次方复杂度
        Span<int> sampledIndices = stackalloc int[ExactPairwiseAxisLimit];
        for (var s = 0; s < ExactPairwiseAxisLimit; s++)
        {
            var pos = (int)((long)s * (activeCount - 1) / (ExactPairwiseAxisLimit - 1));
            sampledIndices[s] = activeIndices[pos];
        }

        var sampleSqSum = 0d;
        var samplePairCount = 0;
        for (var i = 0; i < ExactPairwiseAxisLimit; i++)
        {
            ref readonly var pi = ref pairs[sampledIndices[i]];
            for (var j = i + 1; j < ExactPairwiseAxisLimit; j++)
            {
                ref readonly var pj = ref pairs[sampledIndices[j]];
                var diff = ComputeInterAxisMismatchDegrees(in pi, in pj);
                sampleSqSum += diff * diff;
                samplePairCount++;
            }
        }

        var sampledRms = samplePairCount > 0 ? Math.Sqrt(sampleSqSum / samplePairCount) : 0d;

        var anchor0Idx = activeIndices[0];
        ref readonly var anchor0 = ref pairs[anchor0Idx];
        var anchor1Idx = activeIndices[1];
        var bestAnchorSin = -1d;
        for (var k = 1; k < activeCount; k++)
        {
            var candidateIdx = activeIndices[k];
            var sinVal = CrossNormVec3(anchor0.AxisA, pairs[candidateIdx].AxisA);
            if (sinVal > bestAnchorSin)
            {
                bestAnchorSin = sinVal;
                anchor1Idx = candidateIdx;
            }
        }

        ref readonly var anchor1 = ref pairs[anchor1Idx];
        var anchorSqSum = 0d;
        var anchorCount = 0;
        for (var k = 0; k < activeCount; k++)
        {
            var idx = activeIndices[k];
            ref readonly var pk = ref pairs[idx];
            if (idx != anchor0Idx)
            {
                var diff0 = ComputeInterAxisMismatchDegrees(in anchor0, in pk);
                anchorSqSum += diff0 * diff0;
                anchorCount++;
            }

            if (idx != anchor1Idx && anchor1Idx != anchor0Idx)
            {
                var diff1 = ComputeInterAxisMismatchDegrees(in anchor1, in pk);
                anchorSqSum += diff1 * diff1;
                anchorCount++;
            }
        }

        var anchorRms = anchorCount > 0 ? Math.Sqrt(anchorSqSum / anchorCount) : 0d;
        return Math.Max(sampledRms, anchorRms);
    }

    private static double ComputeInterAxisMismatchDegrees(
        in HandEyeCalibrationRelativeMotionPair left,
        in HandEyeCalibrationRelativeMotionPair right)
    {
        var dotA = Math.Clamp(DotVec3(left.AxisA, right.AxisA), -1d, 1d);
        var dotB = Math.Clamp(DotVec3(left.AxisB, right.AxisB), -1d, 1d);
        return RadiansToDegrees(Math.Acos(dotA) - Math.Acos(dotB));
    }

    private static double ComputeMaxAxisCrossNorm(ReadOnlySpan<HandEyeCalibrationVec3> axes)
    {
        var count = axes.Length;
        if (count < 2)
        {
            return 0d;
        }

        if (count <= ExactPairwiseAxisLimit)
        {
            var maxSinSmall = 0d;
            for (var i = 0; i < count; i++)
            {
                ref readonly var ai = ref axes[i];
                for (var j = i + 1; j < count; j++)
                {
                    var norm = CrossNormVec3(ai, axes[j]);
                    if (norm > maxSinSmall)
                    {
                        maxSinSmall = norm;
                    }
                }
            }

            return Math.Min(1d, maxSinSmall);
        }

        // M > 64 时采用 3x3 二阶散度矩阵特征分解 + 切平面 16 向极值包络 + RP^2 远点迭代，保持 O(M) = O(N^2) 与零堆分配
        var scatter = new double[3, 3];
        for (var i = 0; i < count; i++)
        {
            ref readonly var u = ref axes[i];
            scatter[0, 0] += u.X * u.X;
            scatter[0, 1] += u.X * u.Y;
            scatter[0, 2] += u.X * u.Z;
            scatter[1, 1] += u.Y * u.Y;
            scatter[1, 2] += u.Y * u.Z;
            scatter[2, 2] += u.Z * u.Z;
        }

        scatter[1, 0] = scatter[0, 1];
        scatter[2, 0] = scatter[0, 2];
        scatter[2, 1] = scatter[1, 2];

        JacobiEigenSymmetric3x3(scatter, out var evals, out var evecs);
        var idx0 = 0;
        var idx1 = 1;
        var idx2 = 2;
        if (evals[idx1] > evals[idx0])
        {
            (idx0, idx1) = (idx1, idx0);
        }

        if (evals[idx2] > evals[idx0])
        {
            (idx0, idx2) = (idx2, idx0);
        }

        if (evals[idx2] > evals[idx1])
        {
            (idx1, idx2) = (idx2, idx1);
        }

        var e0 = new HandEyeCalibrationVec3(evecs[0, idx0], evecs[1, idx0], evecs[2, idx0]);
        var e1 = new HandEyeCalibrationVec3(evecs[0, idx1], evecs[1, idx1], evecs[2, idx1]);
        var e2 = new HandEyeCalibrationVec3(evecs[0, idx2], evecs[1, idx2], evecs[2, idx2]);

        const int AngularBins = 16;
        Span<double> dirCos = stackalloc double[AngularBins];
        Span<double> dirSin = stackalloc double[AngularBins];
        Span<double> bestProj = stackalloc double[AngularBins];
        Span<int> bestIdx = stackalloc int[AngularBins];

        for (var d = 0; d < AngularBins; d++)
        {
            var phi = d * (Math.PI / 8d);
            dirCos[d] = Math.Cos(phi);
            dirSin[d] = Math.Sin(phi);
            bestProj[d] = double.NegativeInfinity;
            bestIdx[d] = 0;
        }

        for (var i = 0; i < count; i++)
        {
            ref readonly var u = ref axes[i];
            var sign = DotVec3(u, e0) < 0d ? -1d : 1d;
            var tx = sign * DotVec3(u, e1);
            var ty = sign * DotVec3(u, e2);
            for (var d = 0; d < AngularBins; d++)
            {
                var proj = tx * dirCos[d] + ty * dirSin[d];
                if (proj > bestProj[d])
                {
                    bestProj[d] = proj;
                    bestIdx[d] = i;
                }
            }
        }

        Span<int> pivots = stackalloc int[AngularBins + 4];
        var pivotCount = 0;
        var maxSin = 0d;

        var currentPivot = 0;
        for (var sweep = 0; sweep < 3; sweep++)
        {
            AddUniquePivot(pivots, ref pivotCount, currentPivot);
            ref readonly var pVec = ref axes[currentPivot];
            var farthestIdx = currentPivot;
            var farthestSin = -1d;
            for (var i = 0; i < count; i++)
            {
                var sinVal = CrossNormVec3(pVec, axes[i]);
                if (sinVal > farthestSin)
                {
                    farthestSin = sinVal;
                    farthestIdx = i;
                }
            }

            if (farthestSin > maxSin)
            {
                maxSin = farthestSin;
                if (maxSin >= 1d - 1e-15)
                {
                    return 1d;
                }
            }

            currentPivot = farthestIdx;
        }

        var scannedSweepCount = pivotCount;
        AddUniquePivot(pivots, ref pivotCount, currentPivot);
        for (var d = 0; d < AngularBins; d++)
        {
            AddUniquePivot(pivots, ref pivotCount, bestIdx[d]);
        }

        for (var p = scannedSweepCount; p < pivotCount; p++)
        {
            ref readonly var pVec = ref axes[pivots[p]];
            for (var i = 0; i < count; i++)
            {
                var sinVal = CrossNormVec3(pVec, axes[i]);
                if (sinVal > maxSin)
                {
                    maxSin = sinVal;
                    if (maxSin >= 1d - 1e-15)
                    {
                        return 1d;
                    }
                }
            }
        }

        return Math.Min(1d, maxSin);
    }

    private static void AddUniquePivot(Span<int> pivots, ref int count, int candidate)
    {
        for (var i = 0; i < count; i++)
        {
            if (pivots[i] == candidate)
            {
                return;
            }
        }

        pivots[count++] = candidate;
    }

    private static double DotVec3(HandEyeCalibrationVec3 a, HandEyeCalibrationVec3 b) =>
        a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static double CrossNormVec3(HandEyeCalibrationVec3 a, HandEyeCalibrationVec3 b)
    {
        var cx = a.Y * b.Z - a.Z * b.Y;
        var cy = a.Z * b.X - a.X * b.Z;
        var cz = a.X * b.Y - a.Y * b.X;
        return Math.Sqrt(cx * cx + cy * cy + cz * cz);
    }

    private static void JacobiEigenSymmetric3x3(double[,] symmetric, out double[] eigenvalues, out double[,] eigenvectors)
    {
        var a = (double[,])symmetric.Clone();
        eigenvectors = new[,]
        {
            { 1d, 0d, 0d },
            { 0d, 1d, 0d },
            { 0d, 0d, 1d }
        };

        var normScale = Math.Sqrt(
            a[0, 0] * a[0, 0] + a[1, 1] * a[1, 1] + a[2, 2] * a[2, 2] +
            2d * (a[0, 1] * a[0, 1] + a[0, 2] * a[0, 2] + a[1, 2] * a[1, 2]));
        var eps = Math.Max(1e-30, 1e-15 * normScale);

        ReadOnlySpan<(int P, int Q)> pairs = [(0, 1), (0, 2), (1, 2)];
        for (var sweep = 0; sweep < 25; sweep++)
        {
            var offDiag = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
            if (offDiag <= eps)
            {
                break;
            }

            foreach (var (p, q) in pairs)
            {
                var apq = a[p, q];
                if (Math.Abs(apq) <= eps * 0.1)
                {
                    continue;
                }

                var app = a[p, p];
                var aqq = a[q, q];
                var tau = (aqq - app) / (2d * apq);
                var t = tau >= 0d
                    ? 1d / (tau + Math.Sqrt(1d + tau * tau))
                    : -1d / (-tau + Math.Sqrt(1d + tau * tau));
                var c = 1d / Math.Sqrt(1d + t * t);
                var s = t * c;

                a[p, p] = app - t * apq;
                a[q, q] = aqq + t * apq;
                a[p, q] = 0d;
                a[q, p] = 0d;

                var r = 3 - p - q;
                var arp = a[r, p];
                var arq = a[r, q];
                a[r, p] = c * arp - s * arq;
                a[p, r] = a[r, p];
                a[r, q] = s * arp + c * arq;
                a[q, r] = a[r, q];

                for (var row = 0; row < 3; row++)
                {
                    var vip = eigenvectors[row, p];
                    var viq = eigenvectors[row, q];
                    eigenvectors[row, p] = c * vip - s * viq;
                    eigenvectors[row, q] = s * vip + c * viq;
                }
            }
        }

        eigenvalues = [a[0, 0], a[1, 1], a[2, 2]];
    }

    private static (double[,] R, (double X, double Y, double Z) T) InvertColumnSe3(double[,] r, (double X, double Y, double Z) t)
    {
        var rT = new[,]
        {
            { r[0, 0], r[1, 0], r[2, 0] },
            { r[0, 1], r[1, 1], r[2, 1] },
            { r[0, 2], r[1, 2], r[2, 2] }
        };
        var tInv = (
            -(rT[0, 0] * t.X + rT[0, 1] * t.Y + rT[0, 2] * t.Z),
            -(rT[1, 0] * t.X + rT[1, 1] * t.Y + rT[1, 2] * t.Z),
            -(rT[2, 0] * t.X + rT[2, 1] * t.Y + rT[2, 2] * t.Z));
        return (rT, tInv);
    }

    private static (double[,] R, (double X, double Y, double Z) T) MultiplyColumnSe3(
        double[,] r1,
        (double X, double Y, double Z) t1,
        double[,] r2,
        (double X, double Y, double Z) t2)
    {
        var r = Multiply3x3(r1, r2);
        var t = ApplyRotationPlusTranslation(r1, t2, t1);
        return (r, t);
    }

    private static double[,] Multiply3x3(double[,] a, double[,] b)
    {
        var res = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                res[r, c] = a[r, 0] * b[0, c] + a[r, 1] * b[1, c] + a[r, 2] * b[2, c];
            }
        }

        return res;
    }

    private static double[,] MultiplyTransposeLeft3x3(double[,] a, double[,] b)
    {
        var res = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                res[r, c] = a[0, r] * b[0, c] + a[1, r] * b[1, c] + a[2, r] * b[2, c];
            }
        }

        return res;
    }

    private static (double X, double Y, double Z) ApplyRotation(double[,] r, (double X, double Y, double Z) v) => (
        r[0, 0] * v.X + r[0, 1] * v.Y + r[0, 2] * v.Z,
        r[1, 0] * v.X + r[1, 1] * v.Y + r[1, 2] * v.Z,
        r[2, 0] * v.X + r[2, 1] * v.Y + r[2, 2] * v.Z);

    private static (double X, double Y, double Z) ApplyRotationPlusTranslation(
        double[,] r,
        (double X, double Y, double Z) v,
        (double X, double Y, double Z) t) => (
        r[0, 0] * v.X + r[0, 1] * v.Y + r[0, 2] * v.Z + t.X,
        r[1, 0] * v.X + r[1, 1] * v.Y + r[1, 2] * v.Z + t.Y,
        r[2, 0] * v.X + r[2, 1] * v.Y + r[2, 2] * v.Z + t.Z);

    private static double Determinant3x3(double[,] m) =>
        m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) -
        m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) +
        m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);

    private static void MultiplyMatrixColumn(double[,] m, double[,] v, int col, double[] dst)
    {
        dst[0] = m[0, 0] * v[0, col] + m[0, 1] * v[1, col] + m[0, 2] * v[2, col];
        dst[1] = m[1, 0] * v[0, col] + m[1, 1] * v[1, col] + m[1, 2] * v[2, col];
        dst[2] = m[2, 0] * v[0, col] + m[2, 1] * v[1, col] + m[2, 2] * v[2, col];
    }

    private static double Dot3(double[] a, double[] b) =>
        a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

    private static double[] Cross3(double[] a, double[] b) =>
    [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0]
    ];

    private static bool TryNormalizeVector3(double[] v)
    {
        var norm = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        if (!double.IsFinite(norm) || norm <= 1e-15)
        {
            return false;
        }

        v[0] /= norm;
        v[1] /= norm;
        v[2] /= norm;
        return true;
    }

    private static void BuildOrthogonalUnitVector(double[] u, double[] orthogonal)
    {
        if (Math.Abs(u[0]) <= Math.Abs(u[1]) && Math.Abs(u[0]) <= Math.Abs(u[2]))
        {
            orthogonal[0] = 0d;
            orthogonal[1] = -u[2];
            orthogonal[2] = u[1];
        }
        else if (Math.Abs(u[1]) <= Math.Abs(u[2]))
        {
            orthogonal[0] = -u[2];
            orthogonal[1] = 0d;
            orthogonal[2] = u[0];
        }
        else
        {
            orthogonal[0] = -u[1];
            orthogonal[1] = u[0];
            orthogonal[2] = 0d;
        }

        if (!TryNormalizeVector3(orthogonal))
        {
            orthogonal[0] = 0d;
            orthogonal[1] = 1d;
            orthogonal[2] = 0d;
        }
    }

    private static string ClassifyQuality(double meanError, double maxError, double meanRotationErrorDegrees)
    {
        if (meanError <= 0.0005 && maxError <= 0.0010 && meanRotationErrorDegrees <= 0.5)
        {
            return "good";
        }

        if (meanError <= 0.0015 && maxError <= 0.0030 && meanRotationErrorDegrees <= 1.5)
        {
            return "fair";
        }

        return "poor";
    }

    private static HandEyeCalibrationPureSolveResult FailureSolveResult(
        string code,
        string message,
        HandEyeCalibrationConfigurationKind configuration,
        HandEyeCalibrationSolverKind solver,
        string convention,
        HandEyeCalibrationMotionDiagnostics motionDiagnostics) => new(
        false,
        code,
        message,
        configuration,
        solver,
        convention,
        HandEyeCalibrationPoseMatrix.Identity,
        HandEyeCalibrationPoseMatrix.Identity,
        motionDiagnostics,
        default);

    private static string ExtractLeadingErrorCode(string error, string fallbackCode)
    {
        if (!string.IsNullOrEmpty(error) && error[0] == '[')
        {
            var closeIdx = error.IndexOf(']');
            if (closeIdx > 1)
            {
                return error[1..closeIdx];
            }
        }

        return fallbackCode;
    }

    private static double DegreesToRadians(double degrees) => degrees * (Math.PI / 180d);

    private static double RadiansToDegrees(double radians) => radians * (180d / Math.PI);

    private static Parameter? FindParameter(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));

    private static bool TryReadOptionalStringParameter(
        Operator @operator,
        string paramName,
        out string value,
        out string error)
    {
        value = string.Empty;
        error = string.Empty;

        var param = FindParameter(@operator, paramName);
        if (param?.Value == null)
        {
            return true;
        }

        if (!TryExtractStrictString(param.Value, paramName, allowNull: true, out var raw, out error))
        {
            return false;
        }

        value = raw ?? string.Empty;
        return true;
    }

    private static bool TryReadOptionalCameraMatrixParameter(
        Operator @operator,
        out double[][]? cameraMatrix,
        out string error)
    {
        cameraMatrix = null;
        error = string.Empty;

        var param = FindParameter(@operator, "CameraMatrix");
        if (param?.Value == null)
        {
            return true;
        }

        if (param.Value is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Null)
            {
                return true;
            }

            if (je.ValueKind == JsonValueKind.String)
            {
                return TryValidateOptionalCameraMatrix(je.GetString(), out cameraMatrix, out error);
            }

            if (je.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
            {
                return TryValidateOptionalCameraMatrix(je.GetRawText(), out cameraMatrix, out error);
            }

            error = $"[{InvalidParameterErrorCode}] CameraMatrix parameter has invalid JSON kind '{je.ValueKind}'.";
            return false;
        }

        if (param.Value is string str)
        {
            return TryValidateOptionalCameraMatrix(str, out cameraMatrix, out error);
        }

        error = $"[{InvalidParameterErrorCode}] CameraMatrix parameter must be a string, actual type '{param.Value.GetType().Name}'.";
        return false;
    }

    private static bool TryReadOptionalDistortionCoeffsParameter(
        Operator @operator,
        out double[]? distortionCoeffs,
        out string error)
    {
        distortionCoeffs = null;
        error = string.Empty;

        var param = FindParameter(@operator, "DistortionCoeffs");
        if (param?.Value == null)
        {
            return true;
        }

        if (param.Value is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Null)
            {
                return true;
            }

            if (je.ValueKind == JsonValueKind.String)
            {
                return TryValidateOptionalDistortionCoeffs(je.GetString(), out distortionCoeffs, out error);
            }

            if (je.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
            {
                return TryValidateOptionalDistortionCoeffs(je.GetRawText(), out distortionCoeffs, out error);
            }

            error = $"[{InvalidParameterErrorCode}] DistortionCoeffs parameter has invalid JSON kind '{je.ValueKind}'.";
            return false;
        }

        if (param.Value is string str)
        {
            return TryValidateOptionalDistortionCoeffs(str, out distortionCoeffs, out error);
        }

        error = $"[{InvalidParameterErrorCode}] DistortionCoeffs parameter must be a string, actual type '{param.Value.GetType().Name}'.";
        return false;
    }

    private static bool TryExtractStrictString(
        object? raw,
        string parameterName,
        bool allowNull,
        out string? value,
        out string error)
    {
        value = null;
        error = string.Empty;

        if (raw == null)
        {
            if (allowNull)
            {
                return true;
            }

            error = $"[{InvalidParameterErrorCode}] Parameter '{parameterName}' cannot be null.";
            return false;
        }

        if (raw is string str)
        {
            value = str;
            return true;
        }

        if (raw is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Null && allowNull)
            {
                return true;
            }

            if (je.ValueKind == JsonValueKind.String)
            {
                value = je.GetString();
                return true;
            }

            error = $"[{InvalidParameterErrorCode}] Parameter '{parameterName}' must be a string, actual JSON token '{je.ValueKind}'.";
            return false;
        }

        error = $"[{InvalidParameterErrorCode}] Parameter '{parameterName}' must be a string, actual type '{raw.GetType().Name}'.";
        return false;
    }

    private static bool TryExtractCameraMatrixFromJson(JsonElement element, out double[] flat9, out string error)
    {
        flat9 = [];
        error = string.Empty;

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyCaseInsensitive(element, "intrinsics", out var intrinsicsEl) &&
                intrinsicsEl.ValueKind == JsonValueKind.Object &&
                TryGetPropertyCaseInsensitive(intrinsicsEl, "cameraMatrix", out var nestedCamEl))
            {
                return TryExtractCameraMatrixFromJson(nestedCamEl, out flat9, out error);
            }

            if (TryGetPropertyCaseInsensitive(element, "cameraMatrix", out var camEl))
            {
                return TryExtractCameraMatrixFromJson(camEl, out flat9, out error);
            }

            error = $"[{InvalidParameterErrorCode}] CameraMatrix JSON object must contain 'cameraMatrix' or 'intrinsics.cameraMatrix'.";
            return false;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            error = $"[{InvalidParameterErrorCode}] CameraMatrix JSON must be a 3x3 nested array or 9-number flat array.";
            return false;
        }

        return TryReadExactJsonMatrixOrFlat(element, expectedRows: 3, expectedCols: 3, "CameraMatrix", out flat9, out error);
    }

    private static bool TryExtractDistortionFromJson(JsonElement element, out double[] coeffs, out string error)
    {
        coeffs = [];
        error = string.Empty;

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyCaseInsensitive(element, "distortion", out var distEl) &&
                distEl.ValueKind == JsonValueKind.Object &&
                TryGetPropertyCaseInsensitive(distEl, "coefficients", out var nestedCoeffEl))
            {
                return TryExtractDistortionFromJson(nestedCoeffEl, out coeffs, out error);
            }

            if (TryGetPropertyCaseInsensitive(element, "coefficients", out var coeffEl))
            {
                return TryExtractDistortionFromJson(coeffEl, out coeffs, out error);
            }

            error = $"[{InvalidParameterErrorCode}] DistortionCoeffs JSON object must contain 'coefficients' or 'distortion.coefficients'.";
            return false;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            error = $"[{InvalidParameterErrorCode}] DistortionCoeffs JSON must be a numeric array.";
            return false;
        }

        var list = new List<double>(element.GetArrayLength());
        var idx = 0;
        foreach (var item in element.EnumerateArray())
        {
            if (!TryReadFiniteJsonNumber(item, out var num))
            {
                error = $"[{InvalidParameterErrorCode}] DistortionCoeffs[{idx}] is not a finite number.";
                return false;
            }

            list.Add(num);
            idx++;
        }

        coeffs = list.ToArray();
        return true;
    }

    private static bool TryParsePoseListFromJsonElement(
        JsonElement root,
        out List<HandEyeCalibrationPoseMatrix> poses,
        out string error)
    {
        poses = [];
        error = string.Empty;

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyCaseInsensitive(root, "poses", out var posesArray) ||
                TryGetPropertyCaseInsensitive(root, "matrices", out posesArray))
            {
                return TryParsePoseListFromJsonElement(posesArray, out poses, out error);
            }
        }

        if (root.ValueKind != JsonValueKind.Array)
        {
            error = "Pose list JSON must be an array.";
            return false;
        }

        var index = 0;
        foreach (var item in root.EnumerateArray())
        {
            if (!TryParsePoseFromJsonElement(item, out var pose, out var itemError))
            {
                error = $"Failed to parse pose at index {index}: {itemError}";
                poses = [];
                return false;
            }

            poses.Add(pose);
            index++;
        }

        if (poses.Count == 0)
        {
            error = "Pose list is empty.";
            return false;
        }

        return true;
    }

    private static bool TryParsePoseFromJsonElement(
        JsonElement element,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        error = string.Empty;

        if (element.ValueKind == JsonValueKind.Array)
        {
            if (!TryReadExactJsonMatrixOrFlat(element, expectedRows: 4, expectedCols: 4, "Pose", out var flat16, out error))
            {
                return false;
            }

            return TryCreatePoseFromFlat16(flat16, out pose, out error);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Pose JSON must be an object or array.";
            return false;
        }

        // CalibrationBundleV2 JSON: transform3D.matrix 按列向量 4x4 存储，需按 CalibrationBundleV2PoseHelpers 约定转置
        if (TryGetPropertyCaseInsensitive(element, "transform3D", out var transform3DEl) &&
            transform3DEl.ValueKind == JsonValueKind.Object &&
            TryGetPropertyCaseInsensitive(transform3DEl, "matrix", out var bundleMatrixEl))
        {
            if (!TryReadExactJsonMatrixOrFlat(bundleMatrixEl, expectedRows: 4, expectedCols: 4, "Transform3D.Matrix", out var colFlat16, out error))
            {
                return false;
            }

            return TryCreatePoseFromColumnMajorRows16(colFlat16, out pose, out error);
        }

        if (TryGetPropertyCaseInsensitive(element, "matrix", out var matrixElement))
        {
            return TryParsePoseFromJsonElement(matrixElement, out pose, out error);
        }

        if (TryGetPropertyCaseInsensitive(element, "rotation", out var rotationElement) &&
            TryGetPropertyCaseInsensitive(element, "translation", out var translationElement))
        {
            if (!TryReadExactJsonMatrixOrFlat(rotationElement, expectedRows: 3, expectedCols: 3, "Pose.rotation", out var rot9, out error))
            {
                return false;
            }

            if (!TryReadJsonTranslation3(translationElement, out var tx, out var ty, out var tz, out error))
            {
                return false;
            }

            pose = new HandEyeCalibrationPoseMatrix(
                rot9[0], rot9[1], rot9[2], 0d,
                rot9[3], rot9[4], rot9[5], 0d,
                rot9[6], rot9[7], rot9[8], 0d,
                tx, ty, tz, 1d);
            return true;
        }

        error = "Pose object must contain 'matrix', 'transform3D.matrix', or ('rotation' + 'translation').";
        return false;
    }

    private static bool TryReadExactJsonMatrixOrFlat(
        JsonElement element,
        int expectedRows,
        int expectedCols,
        string label,
        out double[] flatValues,
        out string error)
    {
        flatValues = [];
        error = string.Empty;

        if (element.ValueKind != JsonValueKind.Array)
        {
            error = $"{label} must be an array.";
            return false;
        }

        var topLen = element.GetArrayLength();
        if (topLen == 0)
        {
            error = $"{label} array is empty.";
            return false;
        }

        var firstKind = element[0].ValueKind;
        if (firstKind == JsonValueKind.Array)
        {
            if (topLen != expectedRows)
            {
                error = $"{label} nested array must have {expectedRows} rows, actual={topLen}.";
                return false;
            }

            var buffer = new double[expectedRows * expectedCols];
            var cursor = 0;
            var r = 0;
            foreach (var rowEl in element.EnumerateArray())
            {
                if (rowEl.ValueKind != JsonValueKind.Array || rowEl.GetArrayLength() != expectedCols)
                {
                    var actualCols = rowEl.ValueKind == JsonValueKind.Array ? rowEl.GetArrayLength() : -1;
                    error = $"{label} row {r} must be an array of length {expectedCols}, actual={actualCols}.";
                    return false;
                }

                var c = 0;
                foreach (var cell in rowEl.EnumerateArray())
                {
                    if (!TryReadFiniteJsonNumber(cell, out var val))
                    {
                        error = $"[{NonFinitePoseErrorCode}] {label}[{r}][{c}] is not a finite number.";
                        return false;
                    }

                    buffer[cursor++] = val;
                    c++;
                }

                r++;
            }

            flatValues = buffer;
            return true;
        }

        var expectedTotal = expectedRows * expectedCols;
        if (topLen != expectedTotal)
        {
            error = $"{label} flat array must contain {expectedTotal} numbers or be a {expectedRows}x{expectedCols} nested array (actual length={topLen}).";
            return false;
        }

        var flat = new double[expectedTotal];
        var idx = 0;
        foreach (var item in element.EnumerateArray())
        {
            if (!TryReadFiniteJsonNumber(item, out var val))
            {
                error = $"[{NonFinitePoseErrorCode}] {label}[{idx}] is not a finite number.";
                return false;
            }

            flat[idx++] = val;
        }

        flatValues = flat;
        return true;
    }

    private static bool TryReadJsonTranslation3(
        JsonElement element,
        out double tx,
        out double ty,
        out double tz,
        out string error)
    {
        tx = 0d;
        ty = 0d;
        tz = 0d;
        error = string.Empty;

        if (element.ValueKind == JsonValueKind.Array)
        {
            if (element.GetArrayLength() != 3)
            {
                error = $"Pose.translation array must have length 3, actual={element.GetArrayLength()}.";
                return false;
            }

            if (!TryReadFiniteJsonNumber(element[0], out tx) ||
                !TryReadFiniteJsonNumber(element[1], out ty) ||
                !TryReadFiniteJsonNumber(element[2], out tz))
            {
                error = $"[{NonFinitePoseErrorCode}] Pose.translation contains non-numeric or non-finite values.";
                return false;
            }

            return true;
        }

        if (element.ValueKind == JsonValueKind.Object &&
            TryGetPropertyCaseInsensitive(element, "x", out var xEl) &&
            TryGetPropertyCaseInsensitive(element, "y", out var yEl) &&
            TryGetPropertyCaseInsensitive(element, "z", out var zEl))
        {
            if (!TryReadFiniteJsonNumber(xEl, out tx) ||
                !TryReadFiniteJsonNumber(yEl, out ty) ||
                !TryReadFiniteJsonNumber(zEl, out tz))
            {
                error = $"[{NonFinitePoseErrorCode}] Pose.translation x/y/z contains non-numeric or non-finite values.";
                return false;
            }

            return true;
        }

        error = "Pose.translation must be a 3-number array or {x, y, z} object.";
        return false;
    }

    private static bool TryParsePoseFromDictionary(
        IDictionary dictionary,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in dictionary)
        {
            if (entry.Key is string key)
            {
                normalized[key] = entry.Value;
            }
        }

        return TryParsePoseFromNormalizedDictionary(normalized, out pose, out error);
    }

    private static bool TryParsePoseFromGenericDictionary(
        object raw,
        out bool matchedDictionaryType,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        error = string.Empty;
        matchedDictionaryType = false;

        if (raw is IReadOnlyDictionary<string, object?> readOnlyObjDict)
        {
            matchedDictionaryType = true;
            var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in readOnlyObjDict)
            {
                normalized[kv.Key] = kv.Value;
            }

            return TryParsePoseFromNormalizedDictionary(normalized, out pose, out error);
        }

        var rawType = raw.GetType();
        foreach (var iface in rawType.GetInterfaces())
        {
            if (!iface.IsGenericType)
            {
                continue;
            }

            var def = iface.GetGenericTypeDefinition();
            if ((def == typeof(IReadOnlyDictionary<,>) || def == typeof(IDictionary<,>)) &&
                iface.GetGenericArguments()[0] == typeof(string))
            {
                matchedDictionaryType = true;
                var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                if (raw is IEnumerable entries)
                {
                    foreach (var entry in entries)
                    {
                        if (entry == null)
                        {
                            continue;
                        }

                        var entryType = entry.GetType();
                        var keyProp = entryType.GetProperty("Key");
                        var valProp = entryType.GetProperty("Value");
                        if (keyProp?.GetValue(entry) is string key)
                        {
                            normalized[key] = valProp?.GetValue(entry);
                        }
                    }
                }

                return TryParsePoseFromNormalizedDictionary(normalized, out pose, out error);
            }
        }

        return false;
    }

    private static bool TryParsePoseFromNormalizedDictionary(
        Dictionary<string, object?> dict,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        error = string.Empty;

        if (dict.TryGetValue("transform3D", out var transform3DObj) && transform3DObj != null)
        {
            if (transform3DObj is CalibrationTransform3DV2 typedT3d)
            {
                return TryExtractPoseFromTransform3D(typedT3d.Matrix, out pose, out error);
            }

            if (IsAlreadyRowVectorOrNestedTransform3DPayload(transform3DObj))
            {
                return TryParsePose(transform3DObj, out pose, out error);
            }

            if (TryParsePose(transform3DObj, out var colMajorPose, out error))
            {
                // 若内层是纯 4x4 矩阵或 { matrix: 4x4 } 的 Transform3D（列向量布局），按转置还原为行向量
                pose = TransposePose(in colMajorPose);
                return true;
            }

            return false;
        }

        if (dict.TryGetValue("matrix", out var matrixObj) && matrixObj != null)
        {
            return TryParsePose(matrixObj, out pose, out error);
        }

        if (dict.TryGetValue("rotation", out var rotObj) && rotObj != null &&
            dict.TryGetValue("translation", out var transObj) && transObj != null)
        {
            if (!TryExtractMatrixNumbersFromEnumerable(rotObj, expectedRows: 3, expectedCols: 3, "Pose.rotation", out var rot9, out error))
            {
                return false;
            }

            if (!TryExtractTranslationFromObject(transObj, out var tx, out var ty, out var tz, out error))
            {
                return false;
            }

            pose = new HandEyeCalibrationPoseMatrix(
                rot9[0], rot9[1], rot9[2], 0d,
                rot9[3], rot9[4], rot9[5], 0d,
                rot9[6], rot9[7], rot9[8], 0d,
                tx, ty, tz, 1d);
            return true;
        }

        error = "Pose dictionary must contain 'matrix', 'transform3D', or ('rotation' + 'translation').";
        return false;
    }

    private static bool TryGetSinglePoseInputValue(
        IReadOnlyDictionary<string, object> inputs,
        string canonicalName,
        out bool found,
        out object? value,
        out string error)
    {
        found = false;
        value = null;
        error = string.Empty;

        string? matchedKey = null;
        foreach (var kv in inputs)
        {
            if (!string.Equals(kv.Key, canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey != null)
            {
                error = $"Duplicate case-colliding input key for '{canonicalName}': '{matchedKey}' and '{kv.Key}'.";
                found = false;
                value = null;
                return false;
            }

            matchedKey = kv.Key;
            found = true;
            value = kv.Value;
        }

        return true;
    }

    private static bool IsAlreadyRowVectorOrNestedTransform3DPayload(object raw)
    {
        if (raw is CalibrationTransform3DV2 or HandEyeCalibrationPoseMatrix or System.Numerics.Matrix4x4)
        {
            return true;
        }

        if (raw is JsonElement element && element.ValueKind == JsonValueKind.Object)
        {
            return TryGetPropertyCaseInsensitive(element, "transform3D", out _)
                   || (TryGetPropertyCaseInsensitive(element, "rotation", out _)
                       && TryGetPropertyCaseInsensitive(element, "translation", out _));
        }

        if (raw is string jsonText)
        {
            var trimmed = jsonText.TrimStart();
            if (trimmed.StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    return doc.RootElement.ValueKind == JsonValueKind.Object
                           && (TryGetPropertyCaseInsensitive(doc.RootElement, "transform3D", out _)
                               || (TryGetPropertyCaseInsensitive(doc.RootElement, "rotation", out _)
                                   && TryGetPropertyCaseInsensitive(doc.RootElement, "translation", out _)));
                }
                catch (JsonException)
                {
                    return false;
                }
            }

            return false;
        }

        if (raw is IDictionary nonGenericDict)
        {
            var hasRotation = false;
            var hasTranslation = false;
            foreach (DictionaryEntry entry in nonGenericDict)
            {
                if (entry.Key is not string key)
                {
                    continue;
                }

                if (string.Equals(key, "transform3D", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (string.Equals(key, "rotation", StringComparison.OrdinalIgnoreCase))
                {
                    hasRotation = true;
                }
                else if (string.Equals(key, "translation", StringComparison.OrdinalIgnoreCase))
                {
                    hasTranslation = true;
                }
            }

            return hasRotation && hasTranslation;
        }

        var rawType = raw.GetType();
        foreach (var iface in rawType.GetInterfaces())
        {
            if (!iface.IsGenericType)
            {
                continue;
            }

            var def = iface.GetGenericTypeDefinition();
            if ((def == typeof(IReadOnlyDictionary<,>) || def == typeof(IDictionary<,>)) &&
                iface.GetGenericArguments()[0] == typeof(string) &&
                raw is IEnumerable entries)
            {
                var hasRotation = false;
                var hasTranslation = false;
                foreach (var entry in entries)
                {
                    var key = entry?.GetType().GetProperty("Key")?.GetValue(entry) as string;
                    if (key == null)
                    {
                        continue;
                    }

                    if (string.Equals(key, "transform3D", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    if (string.Equals(key, "rotation", StringComparison.OrdinalIgnoreCase))
                    {
                        hasRotation = true;
                    }
                    else if (string.Equals(key, "translation", StringComparison.OrdinalIgnoreCase))
                    {
                        hasTranslation = true;
                    }
                }

                return hasRotation && hasTranslation;
            }
        }

        return false;
    }

    private static bool TryParsePoseFromEnumerable(
        IEnumerable enumerable,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        if (!TryExtractMatrixNumbersFromEnumerable(enumerable, expectedRows: 4, expectedCols: 4, "Pose", out var flat16, out error))
        {
            return false;
        }

        return TryCreatePoseFromFlat16(flat16, out pose, out error);
    }

    private static bool TryExtractMatrixNumbersFromEnumerable(
        object raw,
        int expectedRows,
        int expectedCols,
        string label,
        out double[] flatValues,
        out string error)
    {
        flatValues = [];
        error = string.Empty;

        if (raw is string text)
        {
            if (text.TrimStart().StartsWith('['))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    return TryReadExactJsonMatrixOrFlat(doc.RootElement, expectedRows, expectedCols, label, out flatValues, out error);
                }
                catch (JsonException ex)
                {
                    error = $"Failed to parse {label} JSON: {ex.Message}";
                    return false;
                }
            }

            if (!TryParseDelimitedDoubleSequence(text, label, out var parsed, out error))
            {
                return false;
            }

            if (parsed.Length != expectedRows * expectedCols)
            {
                error = $"{label} must contain {expectedRows * expectedCols} numbers, actual={parsed.Length}.";
                return false;
            }

            flatValues = parsed;
            return true;
        }

        if (raw is JsonElement je)
        {
            return TryReadExactJsonMatrixOrFlat(je, expectedRows, expectedCols, label, out flatValues, out error);
        }

        if (raw is double[,] arr2d)
        {
            if (arr2d.GetLength(0) != expectedRows || arr2d.GetLength(1) != expectedCols)
            {
                error = $"{label} 2D array must be {expectedRows}x{expectedCols}.";
                return false;
            }

            var buf = new double[expectedRows * expectedCols];
            var k = 0;
            for (var r = 0; r < expectedRows; r++)
            {
                for (var c = 0; c < expectedCols; c++)
                {
                    if (!double.IsFinite(arr2d[r, c]))
                    {
                        error = $"[{NonFinitePoseErrorCode}] {label}[{r},{c}] is not finite.";
                        return false;
                    }

                    buf[k++] = arr2d[r, c];
                }
            }

            flatValues = buf;
            return true;
        }

        if (raw is not IEnumerable seq)
        {
            error = $"{label} must be an array or sequence.";
            return false;
        }

        var items = new List<object?>();
        foreach (var item in seq)
        {
            items.Add(item);
        }

        if (items.Count == 0)
        {
            error = $"{label} sequence is empty.";
            return false;
        }

        if (items[0] is IEnumerable and not string)
        {
            if (items.Count != expectedRows)
            {
                error = $"{label} nested sequence must have {expectedRows} rows, actual={items.Count}.";
                return false;
            }

            var buffer = new double[expectedRows * expectedCols];
            var cursor = 0;
            for (var r = 0; r < expectedRows; r++)
            {
                if (items[r] is not IEnumerable rowSeq || items[r] is string)
                {
                    error = $"{label} row {r} must be a sequence of {expectedCols} numbers.";
                    return false;
                }

                var rowList = new List<object?>();
                foreach (var cell in rowSeq)
                {
                    rowList.Add(cell);
                }

                if (rowList.Count != expectedCols)
                {
                    error = $"{label} row {r} must contain {expectedCols} numbers, actual={rowList.Count}.";
                    return false;
                }

                for (var c = 0; c < expectedCols; c++)
                {
                    if (!TryConvertStrictFiniteDouble(rowList[c], out var num, out var cellError))
                    {
                        error = $"{label}[{r}][{c}]: {cellError}";
                        return false;
                    }

                    buffer[cursor++] = num;
                }
            }

            flatValues = buffer;
            return true;
        }

        var expectedCount = expectedRows * expectedCols;
        if (items.Count != expectedCount)
        {
            error = $"{label} sequence must contain {expectedCount} numbers or {expectedRows}x{expectedCols} rows (actual={items.Count}).";
            return false;
        }

        var flat = new double[expectedCount];
        for (var i = 0; i < expectedCount; i++)
        {
            if (!TryConvertStrictFiniteDouble(items[i], out var num, out var itemError))
            {
                error = $"{label}[{i}]: {itemError}";
                return false;
            }

            flat[i] = num;
        }

        flatValues = flat;
        return true;
    }

    private static bool TryExtractTranslationFromObject(
        object raw,
        out double tx,
        out double ty,
        out double tz,
        out string error)
    {
        tx = 0d;
        ty = 0d;
        tz = 0d;
        error = string.Empty;

        if (raw is Vector3 vec3)
        {
            if (!float.IsFinite(vec3.X) || !float.IsFinite(vec3.Y) || !float.IsFinite(vec3.Z))
            {
                error = $"[{NonFinitePoseErrorCode}] Pose.translation Vector3 contains non-finite values.";
                return false;
            }

            tx = vec3.X;
            ty = vec3.Y;
            tz = vec3.Z;
            return true;
        }

        if (raw is JsonElement je)
        {
            return TryReadJsonTranslation3(je, out tx, out ty, out tz, out error);
        }

        if (raw is IDictionary dict)
        {
            var norm = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in dict)
            {
                if (entry.Key is string k)
                {
                    norm[k] = entry.Value;
                }
            }

            if (norm.TryGetValue("x", out var xv) &&
                norm.TryGetValue("y", out var yv) &&
                norm.TryGetValue("z", out var zv) &&
                TryConvertStrictFiniteDouble(xv, out tx, out error) &&
                TryConvertStrictFiniteDouble(yv, out ty, out error) &&
                TryConvertStrictFiniteDouble(zv, out tz, out error))
            {
                return true;
            }

            error = "Pose.translation dictionary must contain finite x, y, z numbers.";
            return false;
        }

        if (raw is IEnumerable seq and not string)
        {
            var vals = new List<double>(3);
            foreach (var item in seq)
            {
                if (!TryConvertStrictFiniteDouble(item, out var d, out error))
                {
                    return false;
                }

                vals.Add(d);
            }

            if (vals.Count != 3)
            {
                error = $"Pose.translation sequence must have 3 elements, actual={vals.Count}.";
                return false;
            }

            tx = vals[0];
            ty = vals[1];
            tz = vals[2];
            return true;
        }

        error = $"Unsupported Pose.translation type: {raw.GetType().Name}.";
        return false;
    }

    private static bool TryExtractPoseFromCalibrationBundle(
        CalibrationBundleV2 bundle,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        if (bundle.Transform3D == null)
        {
            error = "CalibrationBundleV2 does not contain Transform3D.";
            return false;
        }

        return TryExtractPoseFromTransform3D(bundle.Transform3D.Matrix, out pose, out error);
    }

    private static bool TryExtractPoseFromTransform3D(
        double[][]? matrix,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        error = string.Empty;

        if (matrix == null || !CalibrationBundleV2Json.HasMatrix(matrix, 4, 4))
        {
            error = "Transform3D.Matrix must be 4x4.";
            return false;
        }

        var flat = new double[16];
        var k = 0;
        for (var r = 0; r < 4; r++)
        {
            for (var c = 0; c < 4; c++)
            {
                if (!double.IsFinite(matrix[r][c]))
                {
                    error = $"[{NonFinitePoseErrorCode}] Transform3D.Matrix[{r}][{c}] is not finite.";
                    return false;
                }

                flat[k++] = matrix[r][c];
            }
        }

        return TryCreatePoseFromColumnMajorRows16(flat, out pose, out error);
    }

    private static bool TryCreatePoseFrom2DArray(
        double[,] values,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        error = string.Empty;

        if (values.GetLength(0) != 4 || values.GetLength(1) != 4)
        {
            error = $"Pose 2D array must be 4x4, actual={values.GetLength(0)}x{values.GetLength(1)}.";
            return false;
        }

        var flat = new double[16];
        var k = 0;
        for (var r = 0; r < 4; r++)
        {
            for (var c = 0; c < 4; c++)
            {
                flat[k++] = values[r, c];
            }
        }

        return TryCreatePoseFromFlat16(flat, out pose, out error);
    }

    private static bool TryCreatePoseFrom2DFloatArray(
        float[,] values,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        error = string.Empty;

        if (values.GetLength(0) != 4 || values.GetLength(1) != 4)
        {
            error = $"Pose 2D array must be 4x4, actual={values.GetLength(0)}x{values.GetLength(1)}.";
            return false;
        }

        var flat = new double[16];
        var k = 0;
        for (var r = 0; r < 4; r++)
        {
            for (var c = 0; c < 4; c++)
            {
                flat[k++] = values[r, c];
            }
        }

        return TryCreatePoseFromFlat16(flat, out pose, out error);
    }

    private static bool TryCreatePoseFromFlat16(
        IReadOnlyList<double> values,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationPoseMatrix.Identity;
        error = string.Empty;

        if (values.Count != 16)
        {
            error = $"Pose matrix requires exactly 16 numbers, actual={values.Count}.";
            return false;
        }

        for (var i = 0; i < 16; i++)
        {
            if (!double.IsFinite(values[i]))
            {
                error = $"[{NonFinitePoseErrorCode}] Pose element at index {i} is non-finite.";
                return false;
            }
        }

        pose = new HandEyeCalibrationPoseMatrix(
            values[0], values[1], values[2], values[3],
            values[4], values[5], values[6], values[7],
            values[8], values[9], values[10], values[11],
            values[12], values[13], values[14], values[15]);
        return true;
    }

    private static bool TryCreatePoseFromColumnMajorRows16(
        IReadOnlyList<double> colRows16,
        out HandEyeCalibrationPoseMatrix pose,
        out string error)
    {
        if (!TryCreatePoseFromFlat16(colRows16, out var rawColPose, out error))
        {
            pose = HandEyeCalibrationPoseMatrix.Identity;
            return false;
        }

        pose = TransposePose(in rawColPose);
        return true;
    }

    private static HandEyeCalibrationPoseMatrix TransposePose(in HandEyeCalibrationPoseMatrix m) => new(
        m.M11, m.M21, m.M31, m.M41,
        m.M12, m.M22, m.M32, m.M42,
        m.M13, m.M23, m.M33, m.M43,
        m.M14, m.M24, m.M34, m.M44);

    private static bool TryParseDelimitedDoubleSequence(
        string raw,
        string label,
        out double[] values,
        out string error)
    {
        values = [];
        error = string.Empty;

        var tokens = raw.Split(
            [',', ';', ' ', '\t', '\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            error = $"[{InvalidParameterErrorCode}] {label} contains no numeric values.";
            return false;
        }

        var parsed = new double[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            // 严格使用 NumberStyles.Float（不含 AllowThousands）与 CultureInfo.InvariantCulture
            if (!double.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var val) ||
                !double.IsFinite(val))
            {
                error = $"[{InvalidParameterErrorCode}] {label} token '{tokens[i]}' at index {i} is not a valid finite invariant number.";
                return false;
            }

            parsed[i] = val;
        }

        values = parsed;
        return true;
    }

    private static bool TryConvertStrictFiniteDouble(object? raw, out double value, out string error)
    {
        value = 0d;
        error = string.Empty;

        switch (raw)
        {
            case null:
                error = "Value cannot be null.";
                return false;
            case bool:
                error = "Boolean value is not a valid numeric matrix element.";
                return false;
            case double d:
                if (!double.IsFinite(d))
                {
                    error = $"[{NonFinitePoseErrorCode}] Value is NaN or Infinity.";
                    return false;
                }

                value = d;
                return true;
            case float f:
                if (!float.IsFinite(f))
                {
                    error = $"[{NonFinitePoseErrorCode}] Value is NaN or Infinity.";
                    return false;
                }

                value = f;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case int i32:
                value = i32;
                return true;
            case long i64:
                value = i64;
                return true;
            case short i16:
                value = i16;
                return true;
            case sbyte i8:
                value = i8;
                return true;
            case uint u32:
                value = u32;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case JsonElement je:
                if (!TryReadFiniteJsonNumber(je, out value))
                {
                    error = $"JSON token '{je.ValueKind}' is not a finite number.";
                    return false;
                }

                return true;
            case string str:
                // 严禁 NumberStyles.AllowThousands，拦截 "1,000" 等千分位或区域性小数逗号字符串
                if (!double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                    !double.IsFinite(value))
                {
                    error = $"String '{str}' is not a valid finite invariant number.";
                    return false;
                }

                return true;
            default:
                error = $"Unsupported numeric element type '{raw.GetType().Name}'.";
                return false;
        }
    }

    private static bool TryReadFiniteJsonNumber(JsonElement element, out double value)
    {
        value = 0d;
        return element.ValueKind == JsonValueKind.Number &&
               element.TryGetDouble(out value) &&
               double.IsFinite(value);
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string propertyName, out JsonElement value)
    {
        if (obj.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
