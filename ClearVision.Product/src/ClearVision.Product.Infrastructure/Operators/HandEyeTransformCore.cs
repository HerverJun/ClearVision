using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct HandEyeTransformParameters(
    string InlineCalibrationData,
    bool RequireAcceptedQuality,
    PoseAngleFormat InputPoseFormat,
    PoseAngleFormat OutputAngleFormat,
    string OutputLengthUnitRaw);

public readonly record struct HandEyeTransformComputation(
    Matrix4x4 TargetPoseInBase,
    string TargetPoseInBaseJson,
    double X,
    double Y,
    double Z,
    double Rx,
    double Ry,
    double Rz,
    string CalibrationUnit,
    string OutputUnit,
    string UnitNotice,
    string CalibrationType);

/// <summary>
/// 手眼坐标运行时变换纯托管核心（零 OpenCV 原生依赖）。
/// 消费 CalibrationKindV2.HandEye 4x4 标定包，将相机坐标系下目标位姿转换至机器人基座坐标系：
/// - Eye-in-Hand (TargetFrame=tool): T_base_obj = T_base_tool * T_tool_cam * T_cam_obj
/// - Eye-to-Hand (TargetFrame=base): T_base_obj = T_base_cam * T_cam_obj
/// </summary>
public static class HandEyeTransformCore
{
    public const string CalibrationDataPortName = "CalibrationData";
    public const string ObjectPoseInCameraPortName = "ObjectPoseInCamera";
    public const string RobotFlangePosePortName = "RobotFlangePose";

    public const string DefaultInputPoseFormat = "ZYX_Deg";
    public const string DefaultOutputAngleFormat = "ZYX_Deg";
    public const string DefaultOutputLengthUnit = "Preserve";

    public static readonly string[] DeclaredInputNames =
    [
        CalibrationDataPortName,
        ObjectPoseInCameraPortName,
        RobotFlangePosePortName
    ];

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        return OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, DeclaredInputNames, out error);
    }

    public static bool TryParseParameters(Operator? @operator, out HandEyeTransformParameters parameters, out string error)
    {
        parameters = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var inlineCalibrationData = GetStringParameter(@operator, "CalibrationData", string.Empty);
        if (!TryGetBoolParameter(@operator, "RequireAcceptedQuality", true, out var requireAccepted))
        {
            error = "RequireAcceptedQuality 必须是布尔值。";
            return false;
        }

        var rawInputFormat = GetStringParameter(@operator, "InputPoseFormat", DefaultInputPoseFormat);
        if (!Pose3DRotationMath.TryParseAngleFormat(rawInputFormat, out var inputPoseFormat, out error) ||
            inputPoseFormat == PoseAngleFormat.Matrix4x4)
        {
            if (string.IsNullOrEmpty(error))
            {
                error = "InputPoseFormat 必须是 ZYX_Deg、XYZ_Deg、ZXZ_Deg 或 RotVec_Rad。";
            }

            return false;
        }

        var rawOutputFormat = GetStringParameter(@operator, "OutputAngleFormat", DefaultOutputAngleFormat);
        if (!Pose3DRotationMath.TryParseAngleFormat(rawOutputFormat, out var outputAngleFormat, out error) ||
            outputAngleFormat == PoseAngleFormat.Matrix4x4)
        {
            if (string.IsNullOrEmpty(error))
            {
                error = "OutputAngleFormat 必须是 ZYX_Deg、XYZ_Deg、ZXZ_Deg 或 RotVec_Rad。";
            }

            return false;
        }

        var rawOutputLengthUnit = GetStringParameter(@operator, "OutputLengthUnit", DefaultOutputLengthUnit).Trim();
        if (!string.Equals(rawOutputLengthUnit, DefaultOutputLengthUnit, StringComparison.OrdinalIgnoreCase) &&
            !Pose3DRotationMath.TryParseLengthUnit(rawOutputLengthUnit, out _, out error))
        {
            return false;
        }

        parameters = new HandEyeTransformParameters(
            inlineCalibrationData,
            requireAccepted,
            inputPoseFormat,
            outputAngleFormat,
            rawOutputLengthUnit);
        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryTransform(
        in HandEyeTransformParameters parameters,
        IReadOnlyDictionary<string, object>? inputs,
        out HandEyeTransformComputation result,
        out string error)
    {
        result = default;
        error = string.Empty;

        if (inputs is null)
        {
            error = "HandEyeTransform 算子需要输入数据。";
            return false;
        }

        var calibrationJson = ResolveCalibrationJson(parameters.InlineCalibrationData, inputs);
        if (string.IsNullOrWhiteSpace(calibrationJson))
        {
            error = "缺少手眼标定数据（请连接 CalibrationData 端口或配置 CalibrationData 参数）。";
            return false;
        }

        if (!CalibrationBundleV2Json.TryDeserialize(calibrationJson, out var bundle, out error))
        {
            return false;
        }

        if (bundle.CalibrationKind != CalibrationKindV2.HandEye)
        {
            error = $"HandEyeTransform 仅支持 CalibrationKind=HandEye 标定包，当前为 {bundle.CalibrationKind}。";
            return false;
        }

        if (parameters.RequireAcceptedQuality && !CalibrationBundleV2Json.TryRequireAccepted(bundle, out error))
        {
            return false;
        }

        if (!CalibrationBundleV2Json.TryRequireTransform3D(bundle, out var transform3D, out error) ||
            !CalibrationBundleV2PoseHelpers.TryToMatrix4x4(transform3D.Matrix, out var handEyeMatrix, out error) ||
            !Pose3DRotationMath.TryValidateRigidMatrix4x4(handEyeMatrix, "HandEyeMatrix", out error))
        {
            return false;
        }

        if (!Pose3DRotationMath.TryParseLengthUnit(bundle.Unit, out var calibrationUnit, out var unitError))
        {
            error = $"手眼标定包 Unit 无效（'{bundle.Unit}'）: {unitError}";
            return false;
        }

        bool isEyeInHand;
        if (string.Equals(bundle.TargetFrame.Trim(), "tool", StringComparison.OrdinalIgnoreCase))
        {
            isEyeInHand = true;
        }
        else if (string.Equals(bundle.TargetFrame.Trim(), "base", StringComparison.OrdinalIgnoreCase))
        {
            isEyeInHand = false;
        }
        else
        {
            error = $"无法识别手眼标定包 TargetFrame='{bundle.TargetFrame}'（应为 'tool' 或 'base'）。";
            return false;
        }

        if (!inputs.TryGetValue(ObjectPoseInCameraPortName, out var rawObjPose) || rawObjPose is null)
        {
            error = "缺少必填输入 ObjectPoseInCamera。";
            return false;
        }

        if (!Pose3DRotationMath.TryParsePose(
                rawObjPose,
                parameters.InputPoseFormat,
                allow6D: true,
                requireMatrix4x4: false,
                out var objInCamera,
                out var objError))
        {
            error = $"ObjectPoseInCamera 解析失败: {objError}";
            return false;
        }

        Matrix4x4 targetInBase;
        if (isEyeInHand)
        {
            if (!inputs.TryGetValue(RobotFlangePosePortName, out var rawFlangePose) || rawFlangePose is null)
            {
                error = "Eye-in-Hand（眼在手上，TargetFrame=tool）标定包必须提供当前 RobotFlangePose 输入。";
                return false;
            }

            if (!Pose3DRotationMath.TryParsePose(
                    rawFlangePose,
                    parameters.InputPoseFormat,
                    allow6D: true,
                    requireMatrix4x4: false,
                    out var flangeInBase,
                    out var flangeError))
            {
                error = $"RobotFlangePose 解析失败: {flangeError}";
                return false;
            }

            // 行向量约定下 (T_base_tool * T_tool_cam * T_cam_obj)^T = M_obj_cam * M_cam_tool * M_tool_base
            var targetInTool = Pose3DRotationMath.MultiplyRigid(objInCamera, handEyeMatrix);
            targetInBase = Pose3DRotationMath.MultiplyRigid(targetInTool, flangeInBase);
        }
        else
        {
            // Eye-to-Hand 行向量约定下 (T_base_cam * T_cam_obj)^T = M_obj_cam * M_cam_base
            targetInBase = Pose3DRotationMath.MultiplyRigid(objInCamera, handEyeMatrix);
        }

        var outputUnit = calibrationUnit;
        if (!string.Equals(parameters.OutputLengthUnitRaw, DefaultOutputLengthUnit, StringComparison.OrdinalIgnoreCase))
        {
            Pose3DRotationMath.TryParseLengthUnit(parameters.OutputLengthUnitRaw, out outputUnit, out _);
            targetInBase = Pose3DRotationMath.ScaleTranslation(targetInBase, calibrationUnit, outputUnit);
        }

        var (x, y, z, rx, ry, rz) = Pose3DRotationMath.DecomposeMatrix(targetInBase, parameters.OutputAngleFormat);
        var calUnitSymbol = Pose3DRotationMath.ToUnitSymbol(calibrationUnit);
        var outUnitSymbol = Pose3DRotationMath.ToUnitSymbol(outputUnit);
        var calTypeText = isEyeInHand ? "eye_in_hand" : "eye_to_hand";
        var formula = isEyeInHand
            ? "T_base_obj = T_base_tool * T_tool_cam * T_cam_obj"
            : "T_base_obj = T_base_cam * T_cam_obj";
        var unitNotice =
            $"标定单位={calUnitSymbol}, 输出长度单位={outUnitSymbol}, 输入位姿需与标定单位一致({calUnitSymbol}), 姿态格式={parameters.OutputAngleFormat}, 构型={calTypeText} ({formula})";

        result = new HandEyeTransformComputation(
            targetInBase,
            Pose3DSerialization.ToJson(targetInBase),
            x,
            y,
            z,
            rx,
            ry,
            rz,
            calUnitSymbol,
            outUnitSymbol,
            unitNotice,
            calTypeText);
        return true;
    }

    private static string ResolveCalibrationJson(string inlineValue, IReadOnlyDictionary<string, object> inputs)
    {
        if (inputs.TryGetValue(CalibrationDataPortName, out var rawPort) && rawPort is not null)
        {
            var text = OperatorScalarInputHelper.UnwrapJsonScalar(rawPort)?.ToString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        return inlineValue;
    }

    private static string GetStringParameter(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        return parameter?.GetValue()?.ToString() ?? defaultValue;
    }

    private static bool TryGetBoolParameter(Operator @operator, string name, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            return true;
        }

        var raw = parameter.GetValue();
        return raw is null || OperatorValueConverter.TryParseIndustrialBoolean(raw, out value);
    }
}
