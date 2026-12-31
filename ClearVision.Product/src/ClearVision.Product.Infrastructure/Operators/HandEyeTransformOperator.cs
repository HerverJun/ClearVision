using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 手眼坐标变换算子。
/// 在运行期消费 HandEye 类型 CalibrationBundleV2 标定包，将相机系检测目标位姿转换至机器人基座坐标系。
/// </summary>
[OperatorMeta(
    DisplayName = "手眼坐标变换",
    Description = "消费 HandEye 4x4 标定包，将相机坐标系下的目标位姿转换至机器人基座坐标系并分解输出 X/Y/Z/Rx/Ry/Rz。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "hand-eye-transform",
    Keywords = new[] { "handeye", "transform", "robot", "base", "flange", "camera", "手眼变换" },
    Version = "1.0.0"
)]
[AlgorithmInfo(
    Name = "基于 CalibrationBundleV2(HandEye) 的 SE(3) 手眼运行时坐标链变换",
    CoreApi = "HandEyeTransformCore（CalibrationBundleV2Json + CalibrationBundleV2PoseHelpers + Pose3DRotationMath）",
    ImplementationStrategy = "反序列化并严格校验 HandEye 类型 CalibrationBundleV2（含 Quality.Accepted 门禁与 SE(3) 正交校验），按 TargetFrame 自动识别 eye_in_hand（执行 T_base_tool * T_tool_cam * T_cam_obj，强制要求 RobotFlangePose）或 eye_to_hand（执行 T_base_cam * T_cam_obj）；支持 4x4 矩阵与 6D 位姿多格式输入、可选长度单位换算与欧拉角/旋转矢量分解输出，并显式附带标定单位说明。",
    TimeComplexity = "O(1)（常数级 4x4 双精度刚体矩阵乘法与欧拉/旋转矢量分解）",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[]
    {
        "Eye-in-Hand（眼在手上）或 Eye-to-Hand（眼在手外）手眼标定完成后的产线实时目标位姿计算。",
        "连接 PoseConvert 与 RobotPoseFormat 构建标准机器人视觉引导坐标链路。"
    },
    UnsuitableUseCases = new[]
    {
        "二维像素点到平面世界坐标的单应/仿射映射（请改用 PixelToWorldTransform）。",
        "未完成 HandEyeCalibration 求解或标定包 Quality.Accepted=false 的未验收标定结果直接投产。"
    },
    KnownLimitations = new[]
    {
        "输入的 ObjectPoseInCamera 与 RobotFlangePose 平移量纲必须与标定包 Unit（通常为 m）保持一致。",
        "Eye-in-Hand 模式下必须提供 RobotFlangePose，否则算子将失败关闭。"
    }
)]
[OperatorGenerationDependency(typeof(HandEyeTransformCore))]
[OperatorGenerationDependency(typeof(Pose3DRotationMath))]
[OperatorGenerationDependency(typeof(Pose3DInputParser))]
[OperatorGenerationDependency(typeof(Pose3DSerialization))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Json))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2PoseHelpers))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2))]
[InputPort("CalibrationData", "标定数据", PortDataType.String, IsRequired = false, Description = "HandEye 类型 CalibrationBundleV2 JSON 字符串；未连接时可由同名参数提供。")]
[InputPort("ObjectPoseInCamera", "相机系目标位姿", PortDataType.Any, IsRequired = true, Description = "目标在相机坐标系下的 4x4 齐次位姿矩阵（Matrix4x4 / JSON）或 6D 位姿（[X,Y,Z,Rx,Ry,Rz]）。")]
[InputPort("RobotFlangePose", "机器人法兰位姿", PortDataType.Any, IsRequired = false, Description = "当前机器人在基座坐标系下的末端法兰位姿；Eye-in-Hand 构型下为必填输入。")]
[OutputPort("TargetPoseInBase", "基座系目标矩阵", PortDataType.Any, Description = "目标在机器人基座坐标系下的 4x4 齐次刚体变换矩阵（System.Numerics.Matrix4x4）。")]
[OutputPort("TargetPoseInBaseJson", "基座系位姿JSON", PortDataType.String, Description = "TargetPoseInBase 对应的平台标准 4x4 矩阵 JSON 文本。")]
[OutputPort("X", "X", PortDataType.Float, Description = "目标在机器人基座坐标系下的 X 坐标（单位见 OutputUnit）。")]
[OutputPort("Y", "Y", PortDataType.Float, Description = "目标在机器人基座坐标系下的 Y 坐标（单位见 OutputUnit）。")]
[OutputPort("Z", "Z", PortDataType.Float, Description = "目标在机器人基座坐标系下的 Z 坐标（单位见 OutputUnit）。")]
[OutputPort("Rx", "Rx", PortDataType.Float, Description = "按 OutputAngleFormat 分解的 Rx 姿态分量。")]
[OutputPort("Ry", "Ry", PortDataType.Float, Description = "按 OutputAngleFormat 分解的 Ry 姿态分量。")]
[OutputPort("Rz", "Rz", PortDataType.Float, Description = "按 OutputAngleFormat 分解的 Rz 姿态分量。")]
[OutputPort("CalibrationUnit", "标定单位", PortDataType.String, Description = "手眼标定包声明的长度单位（通常为 m 或 mm）。")]
[OutputPort("OutputUnit", "输出单位", PortDataType.String, Description = "TargetPoseInBase 与 X/Y/Z 实际采用的长度单位（m 或 mm）。")]
[OutputPort("UnitNotice", "单位与构型说明", PortDataType.String, Description = "显式标明标定单位、输出单位、姿态表示及所采用的手眼变换公式。")]
[OutputPort("CalibrationType", "手眼构型", PortDataType.String, Description = "由标定包 TargetFrame 解析得到的手眼构型（eye_in_hand 或 eye_to_hand）。")]
[OperatorParam("CalibrationData", "标定数据 JSON", "string", DefaultValue = "", IsRequired = false, Description = "未连接 CalibrationData 端口时使用的内联 HandEye CalibrationBundleV2 JSON 字符串。")]
[OperatorParam("RequireAcceptedQuality", "要求验收质量门禁", "bool", DefaultValue = true, Description = "是否强制要求标定包 Quality.Accepted 为 true（生产环境建议开启）。")]
[OperatorParam("InputPoseFormat", "6D输入姿态格式", "enum", DefaultValue = HandEyeTransformCore.DefaultInputPoseFormat, Options = new[] { "ZYX_Deg|欧拉角 ZYX (度)", "XYZ_Deg|欧拉角 XYZ (度)", "ZXZ_Deg|欧拉角 ZXZ (度)", "RotVec_Rad|旋转矢量 (弧度)" }, Description = "当 ObjectPoseInCamera 或 RobotFlangePose 传入 6D 位姿而非 4x4 矩阵时使用的旋转表示格式。")]
[OperatorParam("OutputAngleFormat", "输出姿态格式", "enum", DefaultValue = HandEyeTransformCore.DefaultOutputAngleFormat, Options = new[] { "ZYX_Deg|欧拉角 ZYX (度)", "XYZ_Deg|欧拉角 XYZ (度)", "ZXZ_Deg|欧拉角 ZXZ (度)", "RotVec_Rad|旋转矢量 (弧度)" }, Description = "分解输出 Rx/Ry/Rz 时采用的旋转表示格式。")]
[OperatorParam("OutputLengthUnit", "输出长度单位", "enum", DefaultValue = HandEyeTransformCore.DefaultOutputLengthUnit, Options = new[] { "Preserve|保持标定单位", "m|米(m)", "mm|毫米(mm)" }, Description = "选择保持标定包原始单位，或显式换算为米(m) / 毫米(mm)。")]
[OperatorParameterRule(
    "CalibrationData",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "CalibrationData" },
    ReasonCode = "HANDEYE_TRANSFORM_CALIBRATION_DATA")]
public sealed class HandEyeTransformOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.HandEyeTransform;

    public HandEyeTransformOperator(ILogger<HandEyeTransformOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!HandEyeTransformCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!HandEyeTransformCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!HandEyeTransformCore.TryTransform(parameters, inputs, out var computation, out var transformError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(transformError));
        }

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "TargetPoseInBase", computation.TargetPoseInBase },
            { "TargetPoseInBaseJson", computation.TargetPoseInBaseJson },
            { "X", computation.X },
            { "Y", computation.Y },
            { "Z", computation.Z },
            { "Rx", computation.Rx },
            { "Ry", computation.Ry },
            { "Rz", computation.Rz },
            { "CalibrationUnit", computation.CalibrationUnit },
            { "OutputUnit", computation.OutputUnit },
            { "UnitNotice", computation.UnitNotice },
            { "CalibrationType", computation.CalibrationType }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return HandEyeTransformCore.ValidateParameters(@operator);
    }
}
