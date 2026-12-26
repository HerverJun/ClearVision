// HandEyeCalibrationValidatorCore.cs
// 手眼标定三维位姿一致性验证纯托管双精度核心引擎（零 OpenCV P/Invoke 依赖）：
// 1. 严格大小写无关枚举解析与重名参数拦截（支持 eye_in_hand / eye_to_hand 及 UI 选项显示值，严禁静默回退）
// 2. 多格式位姿文化无关解析（InvariantCulture、禁用 AllowThousands、拒绝布尔与非有限值）与最小样本对门禁
// 3. 机器人位姿、标定板位姿与 CalibrationBundleV2 Transform3D 的 SE(3) 右手正交刚体矩阵门禁（齐次行/列、正交度、det=+1）
// 4. 标定包构型一致性核验（handEyeType / Diagnostics calibration_type / 标准 TargetFrame 冲突拦截，兼容自定义坐标系名）
// 5. 全程双精度闭环参考系求解、SO(3) Kabsch 投影均值、Atan2 + double.Hypot 旋转残差、SafeHypot3D 防平方上溢平移残差
// 6. InvariantCulture + WebUtility.HtmlEncode 安全 HTML 诊断报告、建议验证位姿 JSON 生成及后置有限值门禁

using System.Collections;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum HandEyeCalibrationValidatorConfigurationKind
{
    EyeInHand = 0,
    EyeToHand = 1
}

internal readonly record struct HandEyeCalibrationValidatorParameters(
    HandEyeCalibrationValidatorConfigurationKind Configuration,
    string CanonicalCalibrationType);

/// <summary>
/// 双精度 4x4 齐次刚体变换矩阵，存储约定与平台 <see cref="Matrix4x4"/> 及 <see cref="Pose3DSerialization"/> 完全一致：
/// 行向量右乘变换 <c>p_target = p_source * matrix</c>，平移位于第 4 行 <c>(M41, M42, M43)</c>，齐次列为 <c>(M14, M24, M34, M44) = (0, 0, 0, 1)</c>。
/// </summary>
internal readonly record struct HandEyeCalibrationValidatorPoseMatrix(
    double M11, double M12, double M13, double M14,
    double M21, double M22, double M23, double M24,
    double M31, double M32, double M33, double M34,
    double M41, double M42, double M43, double M44)
{
    public static HandEyeCalibrationValidatorPoseMatrix Identity => new(
        1d, 0d, 0d, 0d,
        0d, 1d, 0d, 0d,
        0d, 0d, 1d, 0d,
        0d, 0d, 0d, 1d);

    public static HandEyeCalibrationValidatorPoseMatrix FromMatrix4x4(Matrix4x4 m) => new(
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44);

    public static HandEyeCalibrationValidatorPoseMatrix FromColumnRotationAndTranslation(
        double[,] rCol,
        (double X, double Y, double Z) tCol) => new(
        rCol[0, 0], rCol[1, 0], rCol[2, 0], 0d,
        rCol[0, 1], rCol[1, 1], rCol[2, 1], 0d,
        rCol[0, 2], rCol[1, 2], rCol[2, 2], 0d,
        tCol.X, tCol.Y, tCol.Z, 1d);

    public bool HasAllFiniteElements =>
        double.IsFinite(M11) && double.IsFinite(M12) && double.IsFinite(M13) && double.IsFinite(M14) &&
        double.IsFinite(M21) && double.IsFinite(M22) && double.IsFinite(M23) && double.IsFinite(M24) &&
        double.IsFinite(M31) && double.IsFinite(M32) && double.IsFinite(M33) && double.IsFinite(M34) &&
        double.IsFinite(M41) && double.IsFinite(M42) && double.IsFinite(M43) && double.IsFinite(M44);

    public (double X, double Y, double Z) Translation => (M41, M42, M43);

    public double[,] ExtractColumnRotation() => new[,]
    {
        { M11, M21, M31 },
        { M12, M22, M32 },
        { M13, M23, M33 }
    };

    /// <summary>
    /// 按 <see cref="CalibrationBundleV2PoseHelpers"/> 列向量矩阵约定导出 <c>double[4][4]</c>（平移位于第 4 列，底行为 <c>[0, 0, 0, 1]</c>）。
    /// </summary>
    public double[][] ToBundleColumnVectorJagged() =>
    [
        [NormalizeZero(M11), NormalizeZero(M21), NormalizeZero(M31), NormalizeZero(M41)],
        [NormalizeZero(M12), NormalizeZero(M22), NormalizeZero(M32), NormalizeZero(M42)],
        [NormalizeZero(M13), NormalizeZero(M23), NormalizeZero(M33), NormalizeZero(M43)],
        [NormalizeZero(M14), NormalizeZero(M24), NormalizeZero(M34), NormalizeZero(M44)]
    ];

    public static HandEyeCalibrationValidatorPoseMatrix Multiply(
        in HandEyeCalibrationValidatorPoseMatrix a,
        in HandEyeCalibrationValidatorPoseMatrix b) => new(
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

    public static HandEyeCalibrationValidatorPoseMatrix operator *(
        in HandEyeCalibrationValidatorPoseMatrix left,
        in HandEyeCalibrationValidatorPoseMatrix right) =>
        Multiply(in left, in right);

    private static double NormalizeZero(double value) => value == 0d ? 0d : value;
}

internal readonly record struct HandEyeCalibrationValidatorRigidCheckResult(
    bool IsValid,
    double OrthogonalityFrobeniusError,
    double Determinant,
    double PerspectiveColumnMaxError,
    double HomogeneousScaleError,
    string ErrorCode,
    string ErrorMessage);

internal sealed record HandEyeCalibrationValidatorBundleContext(
    CalibrationBundleV2 SourceBundle,
    HandEyeCalibrationValidatorPoseMatrix HandEyePose,
    HandEyeCalibrationValidatorConfigurationKind? DeclaredConfiguration);

internal sealed record HandEyeCalibrationValidatorEvaluationResult(
    double MeanError,
    double MaxError,
    double MeanRotationErrorDegrees,
    string Quality,
    IReadOnlyList<double> SampleTranslationErrors,
    IReadOnlyList<double> SampleRotationErrorsDegrees,
    string[] Suggestions,
    string SuggestedValidationPosesJson,
    string HtmlReport,
    CalibrationBundleV2 OutputBundle,
    string OutputCalibrationDataJson);

internal static class HandEyeCalibrationValidatorCore
{
    public const string DefaultCalibrationType = "eye_in_hand";
    public const int MinValidationPosePairCount = 2;

    public const double DefaultOrthogonalityTolerance = 1e-3;
    public const double DefaultDeterminantTolerance = 1e-3;
    public const double DefaultPerspectiveTolerance = 1e-5;

    public const string InvalidParameterErrorCode = "HANDEYE_VALIDATOR_INVALID_PARAMETER";
    public const string DuplicateParameterErrorCode = "HANDEYE_VALIDATOR_DUPLICATE_PARAMETER";
    public const string MissingInputErrorCode = "HANDEYE_VALIDATOR_MISSING_INPUT";
    public const string InsufficientPosesErrorCode = "HANDEYE_VALIDATOR_INSUFFICIENT_POSES";
    public const string PoseCountMismatchErrorCode = "HANDEYE_VALIDATOR_POSE_COUNT_MISMATCH";
    public const string NonFinitePoseErrorCode = "HANDEYE_VALIDATOR_POSE_NON_FINITE";
    public const string NonHomogeneousRigidErrorCode = "HANDEYE_VALIDATOR_POSE_NOT_HOMOGENEOUS_RIGID";
    public const string SingularPoseErrorCode = "HANDEYE_VALIDATOR_POSE_SINGULAR";
    public const string ReflectionPoseErrorCode = "HANDEYE_VALIDATOR_POSE_REFLECTION";
    public const string NonOrthogonalPoseErrorCode = "HANDEYE_VALIDATOR_POSE_NON_ORTHOGONAL";
    public const string InvalidBundleErrorCode = "HANDEYE_VALIDATOR_INVALID_BUNDLE";
    public const string ConfigurationMismatchErrorCode = "HANDEYE_VALIDATOR_CONFIGURATION_MISMATCH";
    public const string NonFiniteOutputErrorCode = "HANDEYE_VALIDATOR_NON_FINITE_OUTPUT";

    private static readonly JsonSerializerOptions SuggestedPosesJsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly (double X, double Y, double Z)[] ValidationPoseOffsets =
    [
        (-0.05, 0.00, 0.00),
        (0.05, 0.00, 0.00),
        (0.00, -0.05, 0.00),
        (0.00, 0.05, 0.00),
        (0.00, 0.00, -0.05),
        (0.00, 0.00, 0.05),
        (0.04, 0.04, 0.00),
        (-0.04, -0.04, 0.00)
    ];

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryParseParameters(
        Operator @operator,
        out HandEyeCalibrationValidatorParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadCalibrationTypeParameter(@operator, out var configuration, out var canonicalType, out error))
        {
            return false;
        }

        parameters = new HandEyeCalibrationValidatorParameters(configuration, canonicalType);
        return true;
    }

    public static bool TryReadCalibrationTypeParameter(
        Operator @operator,
        out HandEyeCalibrationValidatorConfigurationKind configuration,
        out string canonicalType,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        configuration = HandEyeCalibrationValidatorConfigurationKind.EyeInHand;
        canonicalType = DefaultCalibrationType;
        error = string.Empty;

        if (!TryFindSingleParameter(@operator, "CalibrationType", out var parameter, out error))
        {
            return false;
        }

        if (parameter?.Value == null)
        {
            return true;
        }

        if (parameter.Value is HandEyeCalibrationValidatorConfigurationKind validatorEnum)
        {
            if (Enum.IsDefined(typeof(HandEyeCalibrationValidatorConfigurationKind), validatorEnum))
            {
                configuration = validatorEnum;
                canonicalType = GetCanonicalCalibrationType(validatorEnum);
                return true;
            }

            error = $"[{InvalidParameterErrorCode}] CalibrationType must be 'eye_in_hand' or 'eye_to_hand'.";
            return false;
        }

        if (parameter.Value is RobotHandEyeCalibrationType robotEnum)
        {
            if (robotEnum == RobotHandEyeCalibrationType.EyeInHand)
            {
                configuration = HandEyeCalibrationValidatorConfigurationKind.EyeInHand;
                canonicalType = "eye_in_hand";
                return true;
            }

            if (robotEnum == RobotHandEyeCalibrationType.EyeToHand)
            {
                configuration = HandEyeCalibrationValidatorConfigurationKind.EyeToHand;
                canonicalType = "eye_to_hand";
                return true;
            }

            error = $"[{InvalidParameterErrorCode}] CalibrationType must be 'eye_in_hand' or 'eye_to_hand'.";
            return false;
        }

        if (parameter.Value is JsonElement jsonElement)
        {
            if (jsonElement.ValueKind == JsonValueKind.Null)
            {
                return true;
            }

            if (jsonElement.ValueKind != JsonValueKind.String)
            {
                error = $"[{InvalidParameterErrorCode}] Parameter 'CalibrationType' must be a string, actual JSON token '{jsonElement.ValueKind}'.";
                return false;
            }

            return TryParseCalibrationTypeString(jsonElement.GetString(), out configuration, out canonicalType, out error);
        }

        if (parameter.Value is string rawText)
        {
            return TryParseCalibrationTypeString(rawText, out configuration, out canonicalType, out error);
        }

        error = $"[{InvalidParameterErrorCode}] Parameter 'CalibrationType' must be a string, actual type '{parameter.Value.GetType().Name}'.";
        return false;
    }

    public static bool TryParseCalibrationTypeString(
        string? raw,
        out HandEyeCalibrationValidatorConfigurationKind configuration,
        out string canonicalType,
        out string error)
    {
        configuration = HandEyeCalibrationValidatorConfigurationKind.EyeInHand;
        canonicalType = DefaultCalibrationType;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"[{InvalidParameterErrorCode}] CalibrationType must be 'eye_in_hand' or 'eye_to_hand'.";
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIndex = trimmed.IndexOf('|');
        string keyToken;
        string? labelToken = null;
        if (pipeIndex >= 0)
        {
            // 仅允许精确的 "value|显示名" 单竖线选项格式
            if (trimmed.IndexOf('|', pipeIndex + 1) >= 0)
            {
                error = $"[{InvalidParameterErrorCode}] CalibrationType must be 'eye_in_hand' or 'eye_to_hand'.";
                return false;
            }

            keyToken = trimmed[..pipeIndex].Trim();
            labelToken = trimmed[(pipeIndex + 1)..].Trim();
        }
        else
        {
            keyToken = trimmed;
        }

        if (keyToken.Equals("eye_in_hand", StringComparison.OrdinalIgnoreCase) &&
            (labelToken is null || string.Equals(labelToken, "眼在手上", StringComparison.Ordinal)))
        {
            configuration = HandEyeCalibrationValidatorConfigurationKind.EyeInHand;
            canonicalType = "eye_in_hand";
            return true;
        }

        if (keyToken.Equals("eye_to_hand", StringComparison.OrdinalIgnoreCase) &&
            (labelToken is null || string.Equals(labelToken, "眼在手外", StringComparison.Ordinal)))
        {
            configuration = HandEyeCalibrationValidatorConfigurationKind.EyeToHand;
            canonicalType = "eye_to_hand";
            return true;
        }

        error = $"[{InvalidParameterErrorCode}] CalibrationType must be 'eye_in_hand' or 'eye_to_hand'.";
        return false;
    }

    public static string GetCanonicalCalibrationType(HandEyeCalibrationValidatorConfigurationKind configuration) =>
        configuration == HandEyeCalibrationValidatorConfigurationKind.EyeToHand
            ? "eye_to_hand"
            : "eye_in_hand";

    public static RobotHandEyeCalibrationType ToRobotCalibrationType(HandEyeCalibrationValidatorConfigurationKind configuration) =>
        configuration == HandEyeCalibrationValidatorConfigurationKind.EyeToHand
            ? RobotHandEyeCalibrationType.EyeToHand
            : RobotHandEyeCalibrationType.EyeInHand;

    public static bool TryResolvePoseInputs(
        IReadOnlyDictionary<string, object>? inputs,
        out List<HandEyeCalibrationValidatorPoseMatrix> robotPoses,
        out List<HandEyeCalibrationValidatorPoseMatrix> boardPoses,
        out string error)
    {
        robotPoses = [];
        boardPoses = [];
        error = string.Empty;

        if (inputs == null)
        {
            error = $"[{MissingInputErrorCode}] RobotPoses and CalibrationBoardPoses are required.";
            return false;
        }

        if (!TryGetSingleInputValue(inputs, "RobotPoses", out var hasRobotKey, out var robotPoseObj, out error))
        {
            return false;
        }

        if (!hasRobotKey || IsNullPayload(robotPoseObj))
        {
            error = $"[{MissingInputErrorCode}] RobotPoses input is required.";
            return false;
        }

        if (!TryParsePoseList(robotPoseObj, out robotPoses, out var robotParseError))
        {
            error = $"Invalid RobotPoses: {robotParseError}";
            return false;
        }

        if (!TryGetSingleInputValue(inputs, "CalibrationBoardPoses", out var hasBoardKey, out var boardPoseObj, out error))
        {
            robotPoses = [];
            return false;
        }

        if (!hasBoardKey || IsNullPayload(boardPoseObj))
        {
            robotPoses = [];
            error = $"[{MissingInputErrorCode}] CalibrationBoardPoses input is required.";
            return false;
        }

        if (!TryParsePoseList(boardPoseObj, out boardPoses, out var boardParseError))
        {
            robotPoses = [];
            error = $"Invalid CalibrationBoardPoses: {boardParseError}";
            return false;
        }

        if (robotPoses.Count != boardPoses.Count)
        {
            var rCount = robotPoses.Count;
            var bCount = boardPoses.Count;
            robotPoses = [];
            boardPoses = [];
            error = $"[{PoseCountMismatchErrorCode}] Robot pose count ({rCount}) must match calibration board pose count ({bCount}).";
            return false;
        }

        if (robotPoses.Count < MinValidationPosePairCount)
        {
            var count = robotPoses.Count;
            robotPoses = [];
            boardPoses = [];
            error = $"[{InsufficientPosesErrorCode}] At least {MinValidationPosePairCount} pose pairs are required for hand-eye consistency validation (actual={count}).";
            return false;
        }

        if (!TryValidateRigidPoseSequence(robotPoses, "RobotPoses", out error) ||
            !TryValidateRigidPoseSequence(boardPoses, "CalibrationBoardPoses", out error))
        {
            robotPoses = [];
            boardPoses = [];
            return false;
        }

        return true;
    }

    public static bool TryResolveCalibrationBundle(
        IReadOnlyDictionary<string, object>? inputs,
        HandEyeCalibrationValidatorConfigurationKind expectedConfiguration,
        out HandEyeCalibrationValidatorBundleContext? bundleContext,
        out string error)
    {
        bundleContext = null;
        error = "CalibrationData is required.";

        if (inputs == null)
        {
            return false;
        }

        if (!TryGetSingleInputValue(inputs, "CalibrationData", out var hasKey, out var rawCalibrationObj, out var keyError))
        {
            error = keyError;
            return false;
        }

        if (!hasKey || IsNullPayload(rawCalibrationObj))
        {
            error = $"[{MissingInputErrorCode}] CalibrationData is required.";
            return false;
        }

        string? calibrationJson;
        if (rawCalibrationObj is string str)
        {
            calibrationJson = str;
        }
        else if (rawCalibrationObj is JsonElement { ValueKind: JsonValueKind.String } jsonStringEl)
        {
            calibrationJson = jsonStringEl.GetString();
        }
        else
        {
            error = $"[{InvalidBundleErrorCode}] Invalid CalibrationData: input must be a CalibrationBundleV2 JSON string, actual type '{rawCalibrationObj!.GetType().Name}'.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(calibrationJson))
        {
            error = $"[{MissingInputErrorCode}] CalibrationData is required.";
            return false;
        }

        return TryParseAndValidateCalibrationBundleJson(
            calibrationJson,
            expectedConfiguration,
            out bundleContext,
            out error);
    }

    public static bool TryParseAndValidateCalibrationBundleJson(
        string calibrationJson,
        HandEyeCalibrationValidatorConfigurationKind expectedConfiguration,
        out HandEyeCalibrationValidatorBundleContext? bundleContext,
        out string error)
    {
        bundleContext = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(calibrationJson))
        {
            error = $"[{MissingInputErrorCode}] CalibrationData is required.";
            return false;
        }

        if (!CalibrationBundleV2Json.TryDeserialize(calibrationJson, out var bundle, out var deserializeError))
        {
            error = $"Invalid CalibrationData: {deserializeError}";
            return false;
        }

        if (bundle.CalibrationKind != CalibrationKindV2.HandEye)
        {
            error = $"[{InvalidBundleErrorCode}] CalibrationData is not HandEye kind: {bundle.CalibrationKind}.";
            return false;
        }

        if (bundle.TransformModel is not (TransformModelV2.Rigid3D or TransformModelV2.Rigid or TransformModelV2.None))
        {
            error = $"[{InvalidBundleErrorCode}] Invalid CalibrationData TransformModel for HandEye: '{bundle.TransformModel}'.";
            return false;
        }

        if (!CalibrationBundleV2Json.TryRequireTransform3D(bundle, out var transform3D, out var requireError))
        {
            error = $"[{InvalidBundleErrorCode}] {requireError}";
            return false;
        }

        if (transform3D.Model is not (TransformModelV2.Rigid3D or TransformModelV2.Rigid))
        {
            error = $"[{InvalidBundleErrorCode}] Invalid Transform3D.Model for HandEye: '{transform3D.Model}'.";
            return false;
        }

        if (transform3D.InverseMatrix != null)
        {
            if (!CalibrationBundleV2Json.HasMatrix(transform3D.InverseMatrix, 4, 4))
            {
                error = $"[{InvalidBundleErrorCode}] Transform3D.InverseMatrix must be a 4x4 matrix when provided.";
                return false;
            }

            if (!IsFiniteJaggedMatrix(transform3D.InverseMatrix))
            {
                error = $"[{NonFinitePoseErrorCode}] Transform3D.InverseMatrix contains non-finite values.";
                return false;
            }
        }

        if (!TryExtractPoseFromColumnVectorMatrix(transform3D.Matrix, out var handEyePose, out var matrixError))
        {
            error = matrixError;
            return false;
        }

        var rigidCheck = EvaluateRigidPose(in handEyePose);
        if (!rigidCheck.IsValid)
        {
            error = $"CalibrationData Transform3D.Matrix is not a valid SE(3) rigid transform: {rigidCheck.ErrorMessage}";
            return false;
        }

        if (!TryValidateBundleConfigurationConsistency(
                calibrationJson,
                bundle,
                expectedConfiguration,
                out var declaredConfiguration,
                out error))
        {
            return false;
        }

        bundleContext = new HandEyeCalibrationValidatorBundleContext(bundle, handEyePose, declaredConfiguration);
        return true;
    }

    public static bool TryEvaluate(
        IReadOnlyList<HandEyeCalibrationValidatorPoseMatrix> baseToToolPoses,
        IReadOnlyList<HandEyeCalibrationValidatorPoseMatrix> cameraToTargetPoses,
        HandEyeCalibrationValidatorBundleContext bundleContext,
        HandEyeCalibrationValidatorConfigurationKind configuration,
        out HandEyeCalibrationValidatorEvaluationResult? result,
        out string error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseToToolPoses);
        ArgumentNullException.ThrowIfNull(cameraToTargetPoses);
        ArgumentNullException.ThrowIfNull(bundleContext);

        result = null;
        error = string.Empty;

        if (baseToToolPoses.Count != cameraToTargetPoses.Count)
        {
            error = $"[{PoseCountMismatchErrorCode}] Robot pose count ({baseToToolPoses.Count}) must match calibration board pose count ({cameraToTargetPoses.Count}).";
            return false;
        }

        var count = baseToToolPoses.Count;
        if (count < MinValidationPosePairCount)
        {
            error = $"[{InsufficientPosesErrorCode}] At least {MinValidationPosePairCount} pose pairs are required for hand-eye consistency validation (actual={count}).";
            return false;
        }

        if (!TryValidateRigidPoseSequence(baseToToolPoses, "RobotPoses", out error) ||
            !TryValidateRigidPoseSequence(cameraToTargetPoses, "CalibrationBoardPoses", out error))
        {
            return false;
        }

        var handEyePose = bundleContext.HandEyePose;
        var handEyeCheck = EvaluateRigidPose(in handEyePose);
        if (!handEyeCheck.IsValid)
        {
            error = $"CalibrationData Transform3D.Matrix is not a valid SE(3) rigid transform: {handEyeCheck.ErrorMessage}";
            return false;
        }

        var normalizedHandEye = NormalizePoseToSe3(in handEyePose);
        if (!normalizedHandEye.HasAllFiniteElements)
        {
            error = $"[{NonFiniteOutputErrorCode}] Normalized hand-eye SE(3) matrix contains non-finite values.";
            return false;
        }

        var referencePoses = new HandEyeCalibrationValidatorPoseMatrix[count];
        var invCount = 1d / count;
        var scaledSumRotCol = new double[3, 3];

        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var targetToCamera = InvertRigidPose(cameraToTargetPoses[i]);
            if (!targetToCamera.HasAllFiniteElements)
            {
                error = $"[{NonFiniteOutputErrorCode}] Inverted CalibrationBoardPoses[{i}] overflowed finite double range.";
                return false;
            }

            HandEyeCalibrationValidatorPoseMatrix reference;
            if (configuration == HandEyeCalibrationValidatorConfigurationKind.EyeInHand)
            {
                var toolToBase = InvertRigidPose(baseToToolPoses[i]);
                if (!toolToBase.HasAllFiniteElements)
                {
                    error = $"[{NonFiniteOutputErrorCode}] Inverted RobotPoses[{i}] overflowed finite double range.";
                    return false;
                }

                reference = targetToCamera * normalizedHandEye * toolToBase;
            }
            else
            {
                var baseToTool = NormalizePoseToSe3(baseToToolPoses[i]);
                reference = targetToCamera * normalizedHandEye * baseToTool;
            }

            if (!reference.HasAllFiniteElements)
            {
                error = $"[{NonFiniteOutputErrorCode}] Closed-loop reference transform at index {i} overflowed finite double range.";
                return false;
            }

            referencePoses[i] = reference;

            var rCol = reference.ExtractColumnRotation();
            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    scaledSumRotCol[r, c] += rCol[r, c] * invCount;
                }
            }
        }

        if (!TryComputeMeanTranslation(referencePoses, out var meanTx, out var meanTy, out var meanTz))
        {
            error = $"[{NonFiniteOutputErrorCode}] Closed-loop mean translation calculation overflowed finite double range.";
            return false;
        }

        var meanRotCol = ProjectToSo3(scaledSumRotCol, out _);

        var translationErrors = new double[count];
        var rotationErrorsDeg = new double[count];
        var sumTransErr = 0d;
        var compTransErr = 0d;
        var maxTransErr = 0d;
        var sumRotErr = 0d;
        var compRotErr = 0d;

        for (var i = 0; i < count; i++)
        {
            var dx = referencePoses[i].M41 - meanTx;
            var dy = referencePoses[i].M42 - meanTy;
            var dz = referencePoses[i].M43 - meanTz;
            if (!double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(dz))
            {
                error = $"[{NonFiniteOutputErrorCode}] Translation residual delta at sample {i} overflowed finite double range.";
                return false;
            }

            var transErr = SafeHypot3D(dx, dy, dz);
            if (!double.IsFinite(transErr) || transErr < 0d)
            {
                error = $"[{NonFiniteOutputErrorCode}] Translation residual norm at sample {i} is non-finite.";
                return false;
            }

            var rotErrDeg = GeodesicRotationDistanceDegrees(referencePoses[i].ExtractColumnRotation(), meanRotCol);
            if (!double.IsFinite(rotErrDeg) || rotErrDeg < 0d)
            {
                error = $"[{NonFiniteOutputErrorCode}] Rotation residual angle at sample {i} is non-finite.";
                return false;
            }

            translationErrors[i] = NormalizeZero(transErr);
            rotationErrorsDeg[i] = NormalizeZero(rotErrDeg);

            NeumaierAdd(ref sumTransErr, ref compTransErr, translationErrors[i] * invCount);
            if (translationErrors[i] > maxTransErr)
            {
                maxTransErr = translationErrors[i];
            }

            NeumaierAdd(ref sumRotErr, ref compRotErr, rotationErrorsDeg[i] * invCount);
        }

        var meanError = NormalizeZero(Math.Max(0d, sumTransErr + compTransErr));
        var maxError = NormalizeZero(Math.Max(0d, maxTransErr));
        var meanRotationErrorDegrees = NormalizeZero(Math.Max(0d, sumRotErr + compRotErr));

        if (!double.IsFinite(meanError) || !double.IsFinite(maxError) || !double.IsFinite(meanRotationErrorDegrees))
        {
            error = $"[{NonFiniteOutputErrorCode}] Summary validation error metrics contain non-finite values.";
            return false;
        }

        var quality = ClassifyQuality(meanError, maxError, meanRotationErrorDegrees);
        var suggestions = BuildSuggestions(baseToToolPoses, meanError, maxError, meanRotationErrorDegrees, quality);

        if (!TryBuildSuggestedValidationPosesJson(baseToToolPoses, out var suggestedPosesJson, out error))
        {
            return false;
        }

        var robotCalibrationType = ToRobotCalibrationType(configuration);
        var htmlReport = BuildHtmlReport(
            robotCalibrationType,
            bundleContext.SourceBundle,
            meanError,
            maxError,
            meanRotationErrorDegrees,
            quality,
            translationErrors,
            rotationErrorsDeg,
            suggestions);

        if (!TryBuildOutputBundle(
                bundleContext.SourceBundle,
                in handEyePose,
                meanError,
                maxError,
                quality,
                suggestions,
                robotCalibrationType,
                count,
                out var outputBundle,
                out error))
        {
            return false;
        }

        var outputCalibrationDataJson = CalibrationBundleV2Json.Serialize(outputBundle!);
        result = new HandEyeCalibrationValidatorEvaluationResult(
            MeanError: meanError,
            MaxError: maxError,
            MeanRotationErrorDegrees: meanRotationErrorDegrees,
            Quality: quality,
            SampleTranslationErrors: translationErrors,
            SampleRotationErrorsDegrees: rotationErrorsDeg,
            Suggestions: suggestions,
            SuggestedValidationPosesJson: suggestedPosesJson,
            HtmlReport: htmlReport,
            OutputBundle: outputBundle!,
            OutputCalibrationDataJson: outputCalibrationDataJson);
        return true;
    }

    public static HandEyeCalibrationValidatorRigidCheckResult EvaluateRigidPose(
        in HandEyeCalibrationValidatorPoseMatrix pose,
        double orthogonalityTolerance = DefaultOrthogonalityTolerance,
        double determinantTolerance = DefaultDeterminantTolerance,
        double perspectiveTolerance = DefaultPerspectiveTolerance)
    {
        if (!pose.HasAllFiniteElements)
        {
            return new HandEyeCalibrationValidatorRigidCheckResult(
                false,
                double.NaN,
                double.NaN,
                double.NaN,
                double.NaN,
                NonFinitePoseErrorCode,
                $"[{NonFinitePoseErrorCode}] Pose matrix contains non-finite values (NaN or Infinity).");
        }

        var translationNorm = SafeHypot3D(pose.M41, pose.M42, pose.M43);
        if (!double.IsFinite(translationNorm))
        {
            return new HandEyeCalibrationValidatorRigidCheckResult(
                false,
                double.NaN,
                double.NaN,
                double.NaN,
                double.NaN,
                NonFinitePoseErrorCode,
                $"[{NonFinitePoseErrorCode}] Pose translation vector norm overflows IEEE-754 double range.");
        }

        var perspErr = Math.Max(Math.Abs(pose.M14), Math.Max(Math.Abs(pose.M24), Math.Abs(pose.M34)));
        var scaleErr = Math.Abs(pose.M44 - 1d);
        if (perspErr > perspectiveTolerance || scaleErr > perspectiveTolerance)
        {
            return new HandEyeCalibrationValidatorRigidCheckResult(
                false,
                0d,
                0d,
                perspErr,
                scaleErr,
                NonHomogeneousRigidErrorCode,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{NonHomogeneousRigidErrorCode}] Pose violates SE(3) homogeneous constraint [0, 0, 0, 1] (max|M14..M34|={perspErr:G6}, |M44-1|={scaleErr:G6})."));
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

        var orthoErr = Math.Sqrt(Math.Max(
            0d,
            e00 * e00 + e11 * e11 + e22 * e22 + 2d * (e01 * e01 + e02 * e02 + e12 * e12)));

        if (!double.IsFinite(det) || !double.IsFinite(orthoErr) || Math.Abs(det) <= 1e-3)
        {
            return new HandEyeCalibrationValidatorRigidCheckResult(
                false,
                orthoErr,
                det,
                perspErr,
                scaleErr,
                SingularPoseErrorCode,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{SingularPoseErrorCode}] Pose rotation submatrix is singular or zero (det={det:G6})."));
        }

        if (det < 0d)
        {
            return new HandEyeCalibrationValidatorRigidCheckResult(
                false,
                orthoErr,
                det,
                perspErr,
                scaleErr,
                ReflectionPoseErrorCode,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{ReflectionPoseErrorCode}] Pose rotation submatrix is a left-handed reflection (det={det:G6} < 0; SE(3) requires det=+1)."));
        }

        if (orthoErr > orthogonalityTolerance || Math.Abs(det - 1d) > determinantTolerance)
        {
            return new HandEyeCalibrationValidatorRigidCheckResult(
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

        return new HandEyeCalibrationValidatorRigidCheckResult(
            true,
            orthoErr,
            det,
            perspErr,
            scaleErr,
            string.Empty,
            string.Empty);
    }

    public static bool TryValidateRigidPoseSequence(
        IReadOnlyList<HandEyeCalibrationValidatorPoseMatrix> poses,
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

    /// <summary>
    /// 防平方上溢与次正规下溢的三维欧氏范数 <c>sqrt(x^2 + y^2 + z^2)</c>。
    /// </summary>
    public static double SafeHypot3D(double x, double y, double z) =>
        double.Hypot(double.Hypot(x, y), z);

    /// <summary>
    /// 双精度高稳定度 SO(3) 测地角残差（单位：度）：
    /// <c>theta = atan2(||vee(R_delta - R_delta^T)|| / 2, (tr(R_delta) - 1) / 2)</c>，
    /// 使用 <see cref="double.Hypot"/> 计算反对称轴范数，在 <c>0° ~ 180°</c> 全域光滑稳定无 <c>NaN</c>。
    /// </summary>
    public static double GeodesicRotationDistanceDegrees(double[,] rLeft, double[,] rRight)
    {
        ArgumentNullException.ThrowIfNull(rLeft);
        ArgumentNullException.ThrowIfNull(rRight);

        var rDelta = MultiplyTransposeLeft3x3(rLeft, rRight);
        return RotationAngleRadiansFromDeltaMatrix(rDelta) * (180d / Math.PI);
    }

    public static double GeodesicRotationDistanceDegrees(
        in HandEyeCalibrationValidatorPoseMatrix left,
        in HandEyeCalibrationValidatorPoseMatrix right) =>
        GeodesicRotationDistanceDegrees(left.ExtractColumnRotation(), right.ExtractColumnRotation());

    public static double RotationAngleRadiansFromDeltaMatrix(double[,] rDelta)
    {
        ArgumentNullException.ThrowIfNull(rDelta);

        var vx = 0.5 * (rDelta[2, 1] - rDelta[1, 2]);
        var vy = 0.5 * (rDelta[0, 2] - rDelta[2, 0]);
        var vz = 0.5 * (rDelta[1, 0] - rDelta[0, 1]);
        var sinNorm = SafeHypot3D(vx, vy, vz);
        if (sinNorm == 0d)
        {
            sinNorm = 0d; // 消除 -0.0，确保 cosTheta < 0 时 Atan2(+0.0, -1.0) 恒为 +pi
        }

        var cosTheta = 0.5 * ((rDelta[0, 0] + rDelta[1, 1] + rDelta[2, 2]) - 1d);
        return Math.Atan2(sinNorm, cosTheta);
    }

    public static HandEyeCalibrationValidatorPoseMatrix NormalizePoseToSe3(in HandEyeCalibrationValidatorPoseMatrix pose)
    {
        var rCol = pose.ExtractColumnRotation();
        var rProj = ProjectToSo3(rCol, out _);
        return HandEyeCalibrationValidatorPoseMatrix.FromColumnRotationAndTranslation(rProj, pose.Translation);
    }

    public static HandEyeCalibrationValidatorPoseMatrix InvertRigidPose(in HandEyeCalibrationValidatorPoseMatrix pose)
    {
        var normalized = NormalizePoseToSe3(in pose);
        var invTx = -(normalized.M41 * normalized.M11 + normalized.M42 * normalized.M12 + normalized.M43 * normalized.M13);
        var invTy = -(normalized.M41 * normalized.M21 + normalized.M42 * normalized.M22 + normalized.M43 * normalized.M23);
        var invTz = -(normalized.M41 * normalized.M31 + normalized.M42 * normalized.M32 + normalized.M43 * normalized.M33);

        return new HandEyeCalibrationValidatorPoseMatrix(
            normalized.M11, normalized.M21, normalized.M31, 0d,
            normalized.M12, normalized.M22, normalized.M32, 0d,
            normalized.M13, normalized.M23, normalized.M33, 0d,
            invTx, invTy, invTz, 1d);
    }

    public static double[,] ProjectToSo3(double[,] matrix, out (double Sigma0, double Sigma1, double Sigma2) singularValues)
    {
        ArgumentNullException.ThrowIfNull(matrix);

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
            var proj0 = u0[0] * u1[0] + u0[1] * u1[1] + u0[2] * u1[2];
            u1[0] -= proj0 * u0[0];
            u1[1] -= proj0 * u0[1];
            u1[2] -= proj0 * u0[2];
            hasValidU1 = TryNormalizeVector3(u1);
        }

        if (!hasValidU1)
        {
            BuildOrthogonalUnitVector(u0, u1);
        }

        var u2 = new[]
        {
            u0[1] * u1[2] - u0[2] * u1[1],
            u0[2] * u1[0] - u0[0] * u1[2],
            u0[0] * u1[1] - u0[1] * u1[0]
        };
        TryNormalizeVector3(u2);

        var rHat = new double[3, 3];
        for (var r = 0; r < 3; r++)
        {
            var u0r = r == 0 ? u0[0] : r == 1 ? u0[1] : u0[2];
            var u1r = r == 0 ? u1[0] : r == 1 ? u1[1] : u1[2];
            var u2r = r == 0 ? u2[0] : r == 1 ? u2[1] : u2[2];
            for (var c = 0; c < 3; c++)
            {
                rHat[r, c] =
                    u0r * vSorted[c, 0] +
                    u1r * vSorted[c, 1] +
                    u2r * vSorted[c, 2];
            }
        }

        return rHat;
    }

    public static bool TryParsePoseList(
        object? raw,
        out List<HandEyeCalibrationValidatorPoseMatrix> poses,
        out string error)
    {
        poses = [];
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            error = "Pose list input is required.";
            return false;
        }

        if (raw is bool)
        {
            error = "Boolean value is not a valid pose list.";
            return false;
        }

        if (raw is IEnumerable<HandEyeCalibrationValidatorPoseMatrix> corePoses)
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
                var pose = HandEyeCalibrationValidatorPoseMatrix.FromMatrix4x4(matrix);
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

        if (raw is Array rankArray && rankArray.Rank > 1)
        {
            error = $"Unsupported multi-dimensional array of rank {rankArray.Rank} as a pose list; pass a list/array of 4x4 matrices.";
            return false;
        }

        if (raw is IEnumerable enumerable and not IDictionary)
        {
            if (IsStringKeyDictionaryType(raw.GetType()))
            {
                error = "A single dictionary cannot be used as a pose list.";
                return false;
            }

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

        error = $"Unsupported pose list input type: {raw!.GetType().Name}";
        return false;
    }

    public static bool TryParsePose(
        object? raw,
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            error = "Pose input is null.";
            return false;
        }

        if (raw is bool)
        {
            error = "Boolean value is not a valid pose.";
            return false;
        }

        if (raw is HandEyeCalibrationValidatorPoseMatrix coreMatrix)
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
            var converted = HandEyeCalibrationValidatorPoseMatrix.FromMatrix4x4(matrix4x4);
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
            if (bundle.Transform3D == null)
            {
                error = "CalibrationBundleV2 does not contain Transform3D.";
                return false;
            }

            return TryExtractPoseFromColumnVectorMatrix(bundle.Transform3D.Matrix, out pose, out error);
        }

        if (raw is CalibrationTransform3DV2 transform3D)
        {
            return TryExtractPoseFromColumnVectorMatrix(transform3D.Matrix, out pose, out error);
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

        if (TryParsePoseFromGenericDictionary(raw!, out var matchedDict, out pose, out error))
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

        error = $"Unsupported pose input type: {raw!.GetType().Name}";
        return false;
    }

    internal static string ClassifyQuality(double meanError, double maxError, double meanRotationErrorDegrees)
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

    internal static string BuildHtmlReport(
        RobotHandEyeCalibrationType calibrationType,
        CalibrationBundleV2? sourceBundle,
        double meanError,
        double maxError,
        double meanRotationErrorDegrees,
        string quality,
        IReadOnlyList<double> translationErrors,
        IReadOnlyList<double> rotationErrorsDegrees,
        IReadOnlyList<string> suggestions)
    {
        var encodedCalibrationType = WebUtility.HtmlEncode(calibrationType.ToString());
        var encodedQuality = WebUtility.HtmlEncode(quality);

        var sb = new StringBuilder(1024);
        sb.AppendLine("<html><head><meta charset=\"utf-8\"><title>HandEye Calibration Report</title></head><body>");
        sb.AppendLine("<h1>Hand-Eye Calibration Validation Report</h1>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<p><strong>Calibration Type:</strong> {encodedCalibrationType}</p>");

        if (sourceBundle != null)
        {
            var encodedSourceFrame = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(sourceBundle.SourceFrame) ? "camera" : sourceBundle.SourceFrame);
            var encodedTargetFrame = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(sourceBundle.TargetFrame)
                ? (calibrationType == RobotHandEyeCalibrationType.EyeInHand ? "tool" : "base")
                : sourceBundle.TargetFrame);
            var encodedUnit = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(sourceBundle.Unit) ? "m" : sourceBundle.Unit);

            sb.Append(CultureInfo.InvariantCulture, $"<p><strong>Frames:</strong> {encodedSourceFrame} -&gt; {encodedTargetFrame} | <strong>Unit:</strong> {encodedUnit}");
            if (!string.IsNullOrWhiteSpace(sourceBundle.ProducerOperator))
            {
                sb.Append(CultureInfo.InvariantCulture, $" | <strong>Source Producer:</strong> {WebUtility.HtmlEncode(sourceBundle.ProducerOperator)}");
            }

            sb.AppendLine("</p>");
        }

        sb.AppendLine("<table border=\"1\" cellspacing=\"0\" cellpadding=\"6\">");
        sb.AppendLine("<tr><th>Metric</th><th>Value</th></tr>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<tr><td>Mean Error</td><td>{FormatInvariantMetric(meanError, "F6", "E6")}</td></tr>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<tr><td>Max Error</td><td>{FormatInvariantMetric(maxError, "F6", "E6")}</td></tr>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<tr><td>Mean Rotation Error (deg)</td><td>{FormatInvariantMetric(meanRotationErrorDegrees, "F3", "E3")}</td></tr>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<tr><td>Quality</td><td>{encodedQuality}</td></tr>");
        sb.AppendLine("</table>");
        sb.AppendLine("<h2>Sample Errors</h2>");
        sb.AppendLine("<table border=\"1\" cellspacing=\"0\" cellpadding=\"6\">");
        sb.AppendLine("<tr><th>#</th><th>Translation Error</th><th>Rotation Error (deg)</th></tr>");

        var sampleCount = Math.Min(translationErrors.Count, rotationErrorsDegrees.Count);
        for (var i = 0; i < sampleCount; i++)
        {
            var idxText = (i + 1).ToString(CultureInfo.InvariantCulture);
            var transText = FormatInvariantMetric(translationErrors[i], "F6", "E6");
            var rotText = FormatInvariantMetric(rotationErrorsDegrees[i], "F3", "E3");
            sb.AppendLine(CultureInfo.InvariantCulture, $"<tr><td>{idxText}</td><td>{transText}</td><td>{rotText}</td></tr>");
        }

        sb.AppendLine("</table>");
        sb.AppendLine("<h2>Suggestions</h2><ul>");
        foreach (var suggestion in suggestions)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"<li>{WebUtility.HtmlEncode(suggestion ?? string.Empty)}</li>");
        }

        sb.AppendLine("</ul></body></html>");
        return sb.ToString();
    }

    private static string FormatInvariantMetric(double value, string standardFormat, string scientificFormat)
    {
        var normalized = NormalizeZero(value);
        var format = Math.Abs(normalized) >= 1e9 ? scientificFormat : standardFormat;
        return normalized.ToString(format, CultureInfo.InvariantCulture);
    }

    private static string[] BuildSuggestions(
        IReadOnlyList<HandEyeCalibrationValidatorPoseMatrix> baseToToolPoses,
        double meanError,
        double maxError,
        double meanRotationErrorDegrees,
        string quality)
    {
        var suggestions = new List<string>(5);

        if (baseToToolPoses.Count < 8)
        {
            suggestions.Add("增加采样姿态到 8-10 组以上，以提升解算稳定性。");
        }

        var translationSpan = ComputeTranslationSpan(baseToToolPoses);
        if (translationSpan < 0.05)
        {
            suggestions.Add("扩大机器人采样空间，避免姿态分布过于集中。");
        }

        if (meanRotationErrorDegrees > 1.0)
        {
            suggestions.Add("增加带明显俯仰/偏航差异的姿态，提升旋转可观测性。");
        }

        if (maxError > 0.002)
        {
            suggestions.Add("检查标定板角点检测与机器人时间同步，剔除异常样本后重新标定。");
        }

        if (string.Equals(quality, "good", StringComparison.Ordinal))
        {
            suggestions.Add("当前标定质量良好，可直接进入验证工位或上线前复核。");
        }

        return suggestions.Count == 0
            ? ["标定结果稳定，建议保留当前样本集作为基线。"]
            : suggestions.ToArray();
    }

    private static double ComputeTranslationSpan(IReadOnlyList<HandEyeCalibrationValidatorPoseMatrix> poses)
    {
        if (poses.Count == 0)
        {
            return 0d;
        }

        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var minY = double.PositiveInfinity;
        var maxY = double.NegativeInfinity;
        var minZ = double.PositiveInfinity;
        var maxZ = double.NegativeInfinity;

        for (var i = 0; i < poses.Count; i++)
        {
            var (x, y, z) = poses[i].Translation;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
            if (z < minZ) minZ = z;
            if (z > maxZ) maxZ = z;
        }

        var spanX = SafeSpan(minX, maxX);
        var spanY = SafeSpan(minY, maxY);
        var spanZ = SafeSpan(minZ, maxZ);
        return Math.Max(spanX, Math.Max(spanY, spanZ));
    }

    private static double SafeSpan(double min, double max)
    {
        var diff = max - min;
        return double.IsFinite(diff) ? Math.Max(0d, diff) : double.MaxValue;
    }

    private static bool TryBuildSuggestedValidationPosesJson(
        IReadOnlyList<HandEyeCalibrationValidatorPoseMatrix> baseToToolPoses,
        out string suggestedPosesJson,
        out string error)
    {
        suggestedPosesJson = "[]";
        error = string.Empty;

        if (!TryComputeMeanTranslation(baseToToolPoses, out var cx, out var cy, out var cz))
        {
            error = $"[{NonFiniteOutputErrorCode}] Failed to compute robot pose center for suggested validation poses.";
            return false;
        }

        var suggested = new List<HandEyeCalibrationValidatorSuggestedPoseDto>(ValidationPoseOffsets.Length);
        for (var i = 0; i < ValidationPoseOffsets.Length; i++)
        {
            var offset = ValidationPoseOffsets[i];
            var px = NormalizeZero(Math.Round(cx + offset.X, 6));
            var py = NormalizeZero(Math.Round(cy + offset.Y, 6));
            var pz = NormalizeZero(Math.Round(cz + offset.Z, 6));
            if (!double.IsFinite(px) || !double.IsFinite(py) || !double.IsFinite(pz))
            {
                error = $"[{NonFiniteOutputErrorCode}] Suggested validation pose at index {i} overflowed finite double range.";
                return false;
            }

            suggested.Add(new HandEyeCalibrationValidatorSuggestedPoseDto([px, py, pz], [0, 0, 0]));
        }

        suggestedPosesJson = JsonSerializer.Serialize(suggested, SuggestedPosesJsonOptions);
        return true;
    }

    private static bool TryBuildOutputBundle(
        CalibrationBundleV2 sourceBundle,
        in HandEyeCalibrationValidatorPoseMatrix handEyePose,
        double meanError,
        double maxError,
        string quality,
        IReadOnlyList<string> suggestions,
        RobotHandEyeCalibrationType calibrationType,
        int sampleCount,
        out CalibrationBundleV2? outputBundle,
        out string error)
    {
        outputBundle = null;
        error = string.Empty;

        if (!double.IsFinite(meanError) || meanError < 0d ||
            !double.IsFinite(maxError) || maxError < 0d)
        {
            error = $"[{NonFiniteOutputErrorCode}] Output CalibrationBundleV2 quality metrics must be non-negative finite numbers.";
            return false;
        }

        var inversePose = InvertRigidPose(in handEyePose);
        if (!handEyePose.HasAllFiniteElements || !inversePose.HasAllFiniteElements)
        {
            error = $"[{NonFiniteOutputErrorCode}] Output CalibrationBundleV2 Transform3D matrix or inverse contains non-finite values.";
            return false;
        }

        var matrixJagged = handEyePose.ToBundleColumnVectorJagged();
        var inverseJagged = inversePose.ToBundleColumnVectorJagged();
        if (!IsFiniteJaggedMatrix(matrixJagged) || !IsFiniteJaggedMatrix(inverseJagged))
        {
            error = $"[{NonFiniteOutputErrorCode}] Serialized Transform3D matrix contains non-finite values.";
            return false;
        }

        var accepted = !string.Equals(quality, "poor", StringComparison.OrdinalIgnoreCase);
        var diagnostics = new List<string>(6)
        {
            $"quality={quality}",
            $"calibration_type={calibrationType}",
            string.Create(CultureInfo.InvariantCulture, $"validated_at={DateTime.UtcNow:O}")
        };

        for (var i = 0; i < suggestions.Count && i < 3; i++)
        {
            diagnostics.Add(suggestions[i]);
        }

        outputBundle = new CalibrationBundleV2
        {
            SchemaVersion = 2,
            BundleId = sourceBundle.BundleId ?? string.Empty,
            CalibrationVersion = sourceBundle.CalibrationVersion ?? string.Empty,
            DatasetFingerprint = sourceBundle.DatasetFingerprint ?? string.Empty,
            CalibrationKind = CalibrationKindV2.HandEye,
            TransformModel = TransformModelV2.Rigid3D,
            SourceFrame = string.IsNullOrWhiteSpace(sourceBundle.SourceFrame) ? "camera" : sourceBundle.SourceFrame,
            TargetFrame = string.IsNullOrWhiteSpace(sourceBundle.TargetFrame)
                ? (calibrationType == RobotHandEyeCalibrationType.EyeInHand ? "tool" : "base")
                : sourceBundle.TargetFrame,
            Unit = string.IsNullOrWhiteSpace(sourceBundle.Unit) ? "m" : sourceBundle.Unit,
            ImageSize = sourceBundle.ImageSize,
            Intrinsics = sourceBundle.Intrinsics,
            Distortion = sourceBundle.Distortion,
            Transform3D = new CalibrationTransform3DV2
            {
                Model = TransformModelV2.Rigid3D,
                Matrix = matrixJagged,
                InverseMatrix = inverseJagged
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = accepted,
                MeanError = meanError,
                MaxError = maxError,
                InlierCount = sampleCount,
                TotalSampleCount = sampleCount,
                Diagnostics = diagnostics
            },
            ProducerOperator = nameof(HandEyeCalibrationValidatorOperator)
        };
        return true;
    }

    private static bool TryValidateBundleConfigurationConsistency(
        string rawJson,
        CalibrationBundleV2 bundle,
        HandEyeCalibrationValidatorConfigurationKind expectedConfiguration,
        out HandEyeCalibrationValidatorConfigurationKind? declaredConfiguration,
        out string error)
    {
        declaredConfiguration = null;
        error = string.Empty;

        // 1. 检查原始 JSON 顶层可选的 handEyeType / calibrationType 字段
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var fieldName in new[] { "handEyeType", "calibrationType" })
                {
                    if (!TryGetPropertyCaseInsensitive(doc.RootElement, fieldName, out var typeEl) ||
                        typeEl.ValueKind == JsonValueKind.Null)
                    {
                        continue;
                    }

                    if (typeEl.ValueKind != JsonValueKind.String)
                    {
                        error = $"[{InvalidBundleErrorCode}] Invalid CalibrationData '{fieldName}': must be a string.";
                        return false;
                    }

                    var rawTypeStr = typeEl.GetString();
                    if (string.IsNullOrWhiteSpace(rawTypeStr))
                    {
                        continue;
                    }

                    if (!TryParseBundleHandEyeConfigurationToken(rawTypeStr, out var jsonConfig))
                    {
                        error = $"[{InvalidBundleErrorCode}] Invalid CalibrationData '{fieldName}' value '{rawTypeStr}'.";
                        return false;
                    }

                    if (declaredConfiguration.HasValue && declaredConfiguration.Value != jsonConfig)
                    {
                        error = $"[{ConfigurationMismatchErrorCode}] CalibrationData contains conflicting hand-eye type declarations.";
                        return false;
                    }

                    declaredConfiguration = jsonConfig;
                }
            }
        }
        catch (JsonException ex)
        {
            error = $"Invalid CalibrationData: {ex.Message}";
            return false;
        }

        // 2. 检查 Quality.Diagnostics 中的 calibration_type=... / hand_eye_type=... 诊断标签
        if (bundle.Quality?.Diagnostics != null)
        {
            foreach (var diag in bundle.Quality.Diagnostics)
            {
                if (string.IsNullOrWhiteSpace(diag))
                {
                    continue;
                }

                var trimmedDiag = diag.Trim();
                string? token = null;
                if (trimmedDiag.StartsWith("calibration_type=", StringComparison.OrdinalIgnoreCase))
                {
                    token = trimmedDiag["calibration_type=".Length..].Trim();
                }
                else if (trimmedDiag.StartsWith("hand_eye_type=", StringComparison.OrdinalIgnoreCase))
                {
                    token = trimmedDiag["hand_eye_type=".Length..].Trim();
                }

                if (string.IsNullOrEmpty(token))
                {
                    continue;
                }

                if (!TryParseBundleHandEyeConfigurationToken(token, out var diagConfig))
                {
                    error = $"[{InvalidBundleErrorCode}] Invalid CalibrationData diagnostic configuration tag '{trimmedDiag}'.";
                    return false;
                }

                if (declaredConfiguration.HasValue && declaredConfiguration.Value != diagConfig)
                {
                    error = $"[{ConfigurationMismatchErrorCode}] CalibrationData contains conflicting hand-eye configuration tags.";
                    return false;
                }

                declaredConfiguration = diagConfig;
            }
        }

        if (declaredConfiguration.HasValue && declaredConfiguration.Value != expectedConfiguration)
        {
            error = $"[{ConfigurationMismatchErrorCode}] CalibrationData configuration '{GetCanonicalCalibrationType(declaredConfiguration.Value)}' does not match operator CalibrationType '{GetCanonicalCalibrationType(expectedConfiguration)}'.";
            return false;
        }

        // 3. 检查标准默认 TargetFrame（"tool" vs "base"）与 CalibrationType 的显式冲突（保留自定义坐标系名兼容性）
        var targetFrame = bundle.TargetFrame?.Trim() ?? string.Empty;
        if (expectedConfiguration == HandEyeCalibrationValidatorConfigurationKind.EyeInHand &&
            targetFrame.Equals("base", StringComparison.OrdinalIgnoreCase))
        {
            error = $"[{ConfigurationMismatchErrorCode}] CalibrationData TargetFrame '{bundle.TargetFrame}' indicates eye_to_hand (camera->base), which conflicts with operator CalibrationType 'eye_in_hand'.";
            return false;
        }

        if (expectedConfiguration == HandEyeCalibrationValidatorConfigurationKind.EyeToHand &&
            targetFrame.Equals("tool", StringComparison.OrdinalIgnoreCase))
        {
            error = $"[{ConfigurationMismatchErrorCode}] CalibrationData TargetFrame '{bundle.TargetFrame}' indicates eye_in_hand (camera->tool), which conflicts with operator CalibrationType 'eye_to_hand'.";
            return false;
        }

        return true;
    }

    private static bool TryParseBundleHandEyeConfigurationToken(
        string raw,
        out HandEyeCalibrationValidatorConfigurationKind configuration)
    {
        if (TryParseCalibrationTypeString(raw, out configuration, out _, out _))
        {
            return true;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("EyeInHand", StringComparison.OrdinalIgnoreCase))
        {
            configuration = HandEyeCalibrationValidatorConfigurationKind.EyeInHand;
            return true;
        }

        if (trimmed.Equals("EyeToHand", StringComparison.OrdinalIgnoreCase))
        {
            configuration = HandEyeCalibrationValidatorConfigurationKind.EyeToHand;
            return true;
        }

        configuration = default;
        return false;
    }

    private static bool TryComputeMeanTranslation(
        IReadOnlyList<HandEyeCalibrationValidatorPoseMatrix> poses,
        out double meanX,
        out double meanY,
        out double meanZ)
    {
        meanX = 0d;
        meanY = 0d;
        meanZ = 0d;

        var count = poses.Count;
        if (count == 0)
        {
            return true;
        }

        if (count == 1)
        {
            meanX = NormalizeZero(poses[0].M41);
            meanY = NormalizeZero(poses[0].M42);
            meanZ = NormalizeZero(poses[0].M43);
            return double.IsFinite(meanX) && double.IsFinite(meanY) && double.IsFinite(meanZ);
        }

        var anchorX = poses[0].M41;
        var anchorY = poses[0].M42;
        var anchorZ = poses[0].M43;
        var sumDx = 0d; var compDx = 0d;
        var sumDy = 0d; var compDy = 0d;
        var sumDz = 0d; var compDz = 0d;
        var shiftOverflowed = false;

        for (var i = 1; i < count; i++)
        {
            var dx = poses[i].M41 - anchorX;
            var dy = poses[i].M42 - anchorY;
            var dz = poses[i].M43 - anchorZ;
            if (!double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(dz))
            {
                shiftOverflowed = true;
                break;
            }

            NeumaierAdd(ref sumDx, ref compDx, dx);
            NeumaierAdd(ref sumDy, ref compDy, dy);
            NeumaierAdd(ref sumDz, ref compDz, dz);
        }

        var invCount = 1d / count;
        if (!shiftOverflowed)
        {
            var mx = anchorX + (sumDx + compDx) * invCount;
            var my = anchorY + (sumDy + compDy) * invCount;
            var mz = anchorZ + (sumDz + compDz) * invCount;
            if (double.IsFinite(mx) && double.IsFinite(my) && double.IsFinite(mz))
            {
                meanX = NormalizeZero(mx);
                meanY = NormalizeZero(my);
                meanZ = NormalizeZero(mz);
                return true;
            }
        }

        var scaledX = 0d; var compScaledX = 0d;
        var scaledY = 0d; var compScaledY = 0d;
        var scaledZ = 0d; var compScaledZ = 0d;
        for (var i = 0; i < count; i++)
        {
            NeumaierAdd(ref scaledX, ref compScaledX, poses[i].M41 * invCount);
            NeumaierAdd(ref scaledY, ref compScaledY, poses[i].M42 * invCount);
            NeumaierAdd(ref scaledZ, ref compScaledZ, poses[i].M43 * invCount);
        }

        meanX = NormalizeZero(scaledX + compScaledX);
        meanY = NormalizeZero(scaledY + compScaledY);
        meanZ = NormalizeZero(scaledZ + compScaledZ);
        return double.IsFinite(meanX) && double.IsFinite(meanY) && double.IsFinite(meanZ);
    }

    private static bool TryFindSingleParameter(
        Operator @operator,
        string parameterName,
        out Parameter? matched,
        out string error)
    {
        matched = null;
        error = string.Empty;

        foreach (var param in @operator.Parameters)
        {
            if (param != null && string.Equals(param.Name, parameterName, StringComparison.OrdinalIgnoreCase))
            {
                if (matched != null)
                {
                    matched = null;
                    error = $"[{DuplicateParameterErrorCode}] Operator contains duplicate parameter '{parameterName}'.";
                    return false;
                }

                matched = param;
            }
        }

        return true;
    }

    private static bool TryGetSingleInputValue(
        IReadOnlyDictionary<string, object> inputs,
        string portName,
        out bool found,
        out object? value,
        out string error)
    {
        found = false;
        value = null;
        error = string.Empty;

        foreach (var kv in inputs)
        {
            if (string.Equals(kv.Key, portName, StringComparison.OrdinalIgnoreCase))
            {
                if (found)
                {
                    value = null;
                    error = $"[{InvalidParameterErrorCode}] Input dictionary contains duplicate case-colliding key '{portName}'.";
                    return false;
                }

                found = true;
                value = kv.Value;
            }
        }

        return true;
    }

    private static bool TryExtractPoseFromColumnVectorMatrix(
        double[][]? matrix,
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
        error = string.Empty;

        if (matrix == null || !CalibrationBundleV2Json.HasMatrix(matrix, 4, 4))
        {
            error = "Transform3D.Matrix must be a 4x4 matrix.";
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

    private static bool TryParsePoseListFromJsonElement(
        JsonElement root,
        out List<HandEyeCalibrationValidatorPoseMatrix> poses,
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
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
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

            pose = new HandEyeCalibrationValidatorPoseMatrix(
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

        if (element[0].ValueKind == JsonValueKind.Array)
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
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
        var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in dictionary)
        {
            if (entry.Key is not string key || string.IsNullOrWhiteSpace(key))
            {
                error = "Pose dictionary contains a null, non-string, or empty key.";
                return false;
            }

            if (!normalized.TryAdd(key, entry.Value))
            {
                error = $"Pose dictionary contains duplicate case-colliding key '{key}'.";
                return false;
            }
        }

        return TryParsePoseFromNormalizedDictionary(normalized, out pose, out error);
    }

    private static bool TryParsePoseFromGenericDictionary(
        object raw,
        out bool matchedDictionaryType,
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
        error = string.Empty;
        matchedDictionaryType = false;

        if (!IsStringKeyDictionaryType(raw.GetType()))
        {
            return false;
        }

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
                if (keyProp?.GetValue(entry) is not string key || string.IsNullOrWhiteSpace(key))
                {
                    error = "Pose dictionary contains an empty key.";
                    return false;
                }

                if (!normalized.TryAdd(key, valProp?.GetValue(entry)))
                {
                    error = $"Pose dictionary contains duplicate case-colliding key '{key}'.";
                    return false;
                }
            }
        }

        return TryParsePoseFromNormalizedDictionary(normalized, out pose, out error);
    }

    private static bool IsStringKeyDictionaryType(Type type)
    {
        foreach (var iface in type.GetInterfaces())
        {
            if (!iface.IsGenericType)
            {
                continue;
            }

            var def = iface.GetGenericTypeDefinition();
            if ((def == typeof(IReadOnlyDictionary<,>) || def == typeof(IDictionary<,>)) &&
                iface.GetGenericArguments()[0] == typeof(string))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryParsePoseFromNormalizedDictionary(
        Dictionary<string, object?> dict,
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
        error = string.Empty;

        if (dict.TryGetValue("transform3D", out var transform3DObj) && !IsNullPayload(transform3DObj))
        {
            if (transform3DObj is CalibrationTransform3DV2 typedT3d)
            {
                return TryExtractPoseFromColumnVectorMatrix(typedT3d.Matrix, out pose, out error);
            }

            if (IsAlreadyRowVectorOrNestedTransform3DPayload(transform3DObj!))
            {
                return TryParsePose(transform3DObj, out pose, out error);
            }

            if (TryParsePose(transform3DObj, out var colMajorPose, out error))
            {
                pose = TransposePose(in colMajorPose);
                return true;
            }

            return false;
        }

        if (dict.TryGetValue("matrix", out var matrixObj) && !IsNullPayload(matrixObj))
        {
            return TryParsePose(matrixObj, out pose, out error);
        }

        if (dict.TryGetValue("rotation", out var rotObj) && !IsNullPayload(rotObj) &&
            dict.TryGetValue("translation", out var transObj) && !IsNullPayload(transObj))
        {
            if (!TryExtractMatrixNumbersFromEnumerable(rotObj!, expectedRows: 3, expectedCols: 3, "Pose.rotation", out var rot9, out error))
            {
                return false;
            }

            if (!TryExtractTranslationFromObject(transObj!, out var tx, out var ty, out var tz, out error))
            {
                return false;
            }

            pose = new HandEyeCalibrationValidatorPoseMatrix(
                rot9[0], rot9[1], rot9[2], 0d,
                rot9[3], rot9[4], rot9[5], 0d,
                rot9[6], rot9[7], rot9[8], 0d,
                tx, ty, tz, 1d);
            return true;
        }

        error = "Pose dictionary must contain 'matrix', 'transform3D', or ('rotation' + 'translation').";
        return false;
    }

    private static bool IsAlreadyRowVectorOrNestedTransform3DPayload(object raw)
    {
        if (raw is CalibrationTransform3DV2 or HandEyeCalibrationValidatorPoseMatrix or System.Numerics.Matrix4x4)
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

        if (IsStringKeyDictionaryType(raw.GetType()) && raw is IEnumerable entries)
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

        return false;
    }

    private static bool TryParsePoseFromEnumerable(
        IEnumerable enumerable,
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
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

        if (raw is float[,] arr2dFloat)
        {
            if (arr2dFloat.GetLength(0) != expectedRows || arr2dFloat.GetLength(1) != expectedCols)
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
                    if (!float.IsFinite(arr2dFloat[r, c]))
                    {
                        error = $"[{NonFinitePoseErrorCode}] {label}[{r},{c}] is not finite.";
                        return false;
                    }

                    buf[k++] = arr2dFloat[r, c];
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
                if (entry.Key is not string k || string.IsNullOrWhiteSpace(k) || !norm.TryAdd(k, entry.Value))
                {
                    error = "Pose.translation dictionary contains invalid or duplicate keys.";
                    return false;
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

        if (IsStringKeyDictionaryType(raw.GetType()) && raw is IEnumerable kvEntries)
        {
            var norm = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in kvEntries)
            {
                if (entry == null)
                {
                    continue;
                }

                var t = entry.GetType();
                if (t.GetProperty("Key")?.GetValue(entry) is not string k ||
                    string.IsNullOrWhiteSpace(k) ||
                    !norm.TryAdd(k, t.GetProperty("Value")?.GetValue(entry)))
                {
                    error = "Pose.translation dictionary contains invalid or duplicate keys.";
                    return false;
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

    private static bool TryCreatePoseFrom2DArray(
        double[,] values,
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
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
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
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
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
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

        pose = new HandEyeCalibrationValidatorPoseMatrix(
            values[0], values[1], values[2], values[3],
            values[4], values[5], values[6], values[7],
            values[8], values[9], values[10], values[11],
            values[12], values[13], values[14], values[15]);
        return true;
    }

    private static bool TryCreatePoseFromColumnMajorRows16(
        IReadOnlyList<double> colRows16,
        out HandEyeCalibrationValidatorPoseMatrix pose,
        out string error)
    {
        if (!TryCreatePoseFromFlat16(colRows16, out var rawColPose, out error))
        {
            pose = HandEyeCalibrationValidatorPoseMatrix.Identity;
            return false;
        }

        pose = TransposePose(in rawColPose);
        return true;
    }

    private static HandEyeCalibrationValidatorPoseMatrix TransposePose(in HandEyeCalibrationValidatorPoseMatrix m) => new(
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

    private static bool IsFiniteJaggedMatrix(double[][] matrix)
    {
        for (var r = 0; r < matrix.Length; r++)
        {
            var row = matrix[r];
            if (row == null)
            {
                return false;
            }

            for (var c = 0; c < row.Length; c++)
            {
                if (!double.IsFinite(row[c]))
                {
                    return false;
                }
            }
        }

        return true;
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

    private static bool TryNormalizeVector3(double[] v)
    {
        var norm = SafeHypot3D(v[0], v[1], v[2]);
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

    private static void JacobiEigenSymmetric3x3(double[,] symmetric, out double[] eigenvalues, out double[,] eigenvectors)
    {
        var a = (double[,])symmetric.Clone();
        eigenvectors = new[,]
        {
            { 1d, 0d, 0d },
            { 0d, 1d, 0d },
            { 0d, 0d, 1d }
        };

        var diagNorm = SafeHypot3D(a[0, 0], a[1, 1], a[2, 2]);
        var offNorm = SafeHypot3D(a[0, 1], a[0, 2], a[1, 2]);
        var normScale = double.Hypot(diagNorm, Math.Sqrt(2d) * offNorm);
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
                var hypTau = double.Hypot(1d, tau);
                var t = tau >= 0d
                    ? 1d / (tau + hypTau)
                    : -1d / (-tau + hypTau);
                var c = 1d / double.Hypot(1d, t);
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

    private static void NeumaierAdd(ref double sum, ref double compensation, double term)
    {
        var t = sum + term;
        if (Math.Abs(sum) >= Math.Abs(term))
        {
            compensation += (sum - t) + term;
        }
        else
        {
            compensation += (term - t) + sum;
        }

        sum = t;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static double NormalizeZero(double value) => value == 0d ? 0d : value;
}

internal sealed record HandEyeCalibrationValidatorSuggestedPoseDto(
    double[] translation,
    int[] rpy_degrees);
