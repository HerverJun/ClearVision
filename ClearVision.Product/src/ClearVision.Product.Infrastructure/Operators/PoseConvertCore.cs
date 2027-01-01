using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct PoseConvertParameters(
    PoseLengthUnit SourceLengthUnit,
    PoseLengthUnit TargetLengthUnit,
    PoseAngleFormat SourceAngleFormat,
    PoseAngleFormat TargetAngleFormat);

public readonly record struct PoseConvertComputation(
    Matrix4x4 PoseMatrix,
    string PoseMatrixJson,
    double[] PoseArray,
    double X,
    double Y,
    double Z,
    double Rx,
    double Ry,
    double Rz,
    string TargetLengthUnit,
    string TargetAngleFormat);

/// <summary>
/// 6D 位姿长度单位（m <-> mm）与姿态表示（Matrix4x4 / ZYX_Deg / XYZ_Deg / ZXZ_Deg / RotVec_Rad）
/// 显式转换纯托管核心（零 OpenCV 原生依赖），消除 1000x 与 57.3x 量纲错配。
/// </summary>
public static class PoseConvertCore
{
    public const string PosePortName = "Pose";
    public const string XPortName = "X";
    public const string YPortName = "Y";
    public const string ZPortName = "Z";
    public const string RxPortName = "Rx";
    public const string RyPortName = "Ry";
    public const string RzPortName = "Rz";

    public const string DefaultSourceLengthUnit = "m";
    public const string DefaultTargetLengthUnit = "mm";
    public const string DefaultSourceAngleFormat = "Matrix4x4";
    public const string DefaultTargetAngleFormat = "ZYX_Deg";

    public static readonly string[] DeclaredInputNames =
    [
        PosePortName,
        XPortName,
        YPortName,
        ZPortName,
        RxPortName,
        RyPortName,
        RzPortName
    ];

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        return OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, DeclaredInputNames, out error);
    }

    public static bool TryParseParameters(Operator? @operator, out PoseConvertParameters parameters, out string error)
    {
        parameters = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        if (!Pose3DRotationMath.TryParseLengthUnit(
                GetStringParameter(@operator, "SourceLengthUnit", DefaultSourceLengthUnit),
                out var sourceUnit,
                out error) ||
            !Pose3DRotationMath.TryParseLengthUnit(
                GetStringParameter(@operator, "TargetLengthUnit", DefaultTargetLengthUnit),
                out var targetUnit,
                out error) ||
            !Pose3DRotationMath.TryParseAngleFormat(
                GetStringParameter(@operator, "SourceAngleFormat", DefaultSourceAngleFormat),
                out var sourceAngleFormat,
                out error) ||
            !Pose3DRotationMath.TryParseAngleFormat(
                GetStringParameter(@operator, "TargetAngleFormat", DefaultTargetAngleFormat),
                out var targetAngleFormat,
                out error))
        {
            return false;
        }

        parameters = new PoseConvertParameters(sourceUnit, targetUnit, sourceAngleFormat, targetAngleFormat);
        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryConvert(
        in PoseConvertParameters parameters,
        IReadOnlyDictionary<string, object>? inputs,
        out PoseConvertComputation result,
        out string error)
    {
        result = default;
        error = string.Empty;

        if (inputs is null)
        {
            error = "PoseConvert 算子需要输入数据。";
            return false;
        }

        Matrix4x4 sourceMatrix;
        if (inputs.TryGetValue(PosePortName, out var rawPose) && rawPose is not null)
        {
            var requireMatrix = parameters.SourceAngleFormat == PoseAngleFormat.Matrix4x4;
            if (!Pose3DRotationMath.TryParsePose(
                    rawPose,
                    parameters.SourceAngleFormat,
                    allow6D: !requireMatrix,
                    requireMatrix4x4: requireMatrix,
                    out sourceMatrix,
                    out error))
            {
                return false;
            }
        }
        else if (parameters.SourceAngleFormat == PoseAngleFormat.Matrix4x4)
        {
            error = "SourceAngleFormat 为 Matrix4x4 时，必须提供 Pose 输入端口。";
            return false;
        }
        else
        {
            var hasAnyScalar =
                inputs.ContainsKey(XPortName) || inputs.ContainsKey(YPortName) || inputs.ContainsKey(ZPortName) ||
                inputs.ContainsKey(RxPortName) || inputs.ContainsKey(RyPortName) || inputs.ContainsKey(RzPortName);
            if (!hasAnyScalar)
            {
                error = "请提供 Pose 输入端口或至少一个 X/Y/Z/Rx/Ry/Rz 标量输入。";
                return false;
            }

            if (!TryReadScalar(inputs, XPortName, out var inX, out error) ||
                !TryReadScalar(inputs, YPortName, out var inY, out error) ||
                !TryReadScalar(inputs, ZPortName, out var inZ, out error) ||
                !TryReadScalar(inputs, RxPortName, out var inRx, out error) ||
                !TryReadScalar(inputs, RyPortName, out var inRy, out error) ||
                !TryReadScalar(inputs, RzPortName, out var inRz, out error))
            {
                return false;
            }

            sourceMatrix = Pose3DRotationMath.FromPose6D(parameters.SourceAngleFormat, inX, inY, inZ, inRx, inRy, inRz);
        }

        var targetMatrix = Pose3DRotationMath.ScaleTranslation(
            sourceMatrix,
            parameters.SourceLengthUnit,
            parameters.TargetLengthUnit);

        var (x, y, z, rx, ry, rz) = Pose3DRotationMath.DecomposeMatrix(targetMatrix, parameters.TargetAngleFormat);

        result = new PoseConvertComputation(
            targetMatrix,
            Pose3DSerialization.ToJson(targetMatrix),
            [x, y, z, rx, ry, rz],
            x,
            y,
            z,
            rx,
            ry,
            rz,
            Pose3DRotationMath.ToUnitSymbol(parameters.TargetLengthUnit),
            parameters.TargetAngleFormat.ToString());
        return true;
    }

    private static bool TryReadScalar(
        IReadOnlyDictionary<string, object> inputs,
        string portName,
        out double value,
        out string error)
    {
        value = 0.0;
        error = string.Empty;

        if (!inputs.TryGetValue(portName, out var raw) || raw is null)
        {
            return true;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(raw);
        if (unwrapped is null)
        {
            return true;
        }

        if (!Pose3DRotationMath.TryConvertFiniteDouble(unwrapped, out value))
        {
            error = $"输入端口 '{portName}' 必须是有限数值。";
            return false;
        }

        return true;
    }

    private static string GetStringParameter(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        return parameter?.GetValue()?.ToString() ?? defaultValue;
    }
}
