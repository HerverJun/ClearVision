using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 位姿单位与姿态表示显式转换算子。
/// 支持长度单位（m <-> mm）与姿态表示（Matrix4x4 / ZYX_Deg / XYZ_Deg / ZXZ_Deg / RotVec_Rad）之间的无歧义互转。
/// </summary>
[OperatorMeta(
    DisplayName = "位姿单位姿态转换",
    Description = "显式转换 6D 位姿的长度单位（m <-> mm）与旋转姿态表示（Matrix4x4 / ZYX_Deg / XYZ_Deg / ZXZ_Deg / RotVec_Rad）。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "pose-convert",
    Keywords = new[] { "pose", "convert", "euler", "rotvec", "rodrigues", "matrix4x4", "mm", "m", "姿态转换" },
    Version = "1.0.0"
)]
[AlgorithmInfo(
    Name = "基于双精度 SO(3)/SE(3) 的三维位姿长度单位与姿态角显式互转",
    CoreApi = "PoseConvertCore -> Pose3DRotationMath（Shepperd 四元数奇异点免疫转换 + Rodrigues 轴角 + 显式 m/mm 缩放）",
    ImplementationStrategy = "强制显式配置源/目标长度单位（m 或 mm）与源/目标姿态格式（Matrix4x4、ZYX_Deg、XYZ_Deg、ZXZ_Deg、RotVec_Rad）；支持 4x4 齐次矩阵、6 元素数组/字典与标量 X~Rz 端口输入，内部经双精度 SO(3) 投影与四元数无奇异点转换后再按目标量纲输出 Matrix4x4、6D 数组与分解标量，彻底消除 1000 倍与 57.3 倍量纲错配。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[]
    {
        "将手眼标定输出的米（m）级 4x4 矩阵转换为工业机器人控制器所需的毫米（mm）与 ZYX 欧拉角（KUKA/ABB/FANUC）或旋转矢量（UR）。",
        "将机器人上报的 mm + 欧拉角/旋转矢量转换为手眼链路所需的 m + Matrix4x4。"
    },
    UnsuitableUseCases = new[]
    {
        "一维长度/像素标量单位换算（请使用 UnitConvert 算子）。",
        "不同物理坐标系之间的空间变换（请使用 HandEyeTransform 或 PixelToWorldTransform）。"
    },
    KnownLimitations = new[]
    {
        "当 TargetAngleFormat 设为 Matrix4x4 时，分解输出端口 Rx/Ry/Rz 默认按 ZYX_Deg 投影展示，请以 PoseMatrix 或选择目标欧拉/轴角格式为准。",
        "欧拉角在万向节锁奇异点处不唯一，但重建得到的旋转矩阵与物理姿态完全等价。"
    }
)]
[OperatorGenerationDependency(typeof(PoseConvertCore))]
[OperatorGenerationDependency(typeof(Pose3DRotationMath))]
[OperatorGenerationDependency(typeof(Pose3DInputParser))]
[OperatorGenerationDependency(typeof(Pose3DSerialization))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("Pose", "输入位姿", PortDataType.Any, IsRequired = false, Description = "待转换的 4x4 矩阵（Matrix4x4 / JSON）或 6D 位姿（[X,Y,Z,Rx,Ry,Rz] / 字典）。")]
[InputPort("X", "X", PortDataType.Float, IsRequired = false, Description = "当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 X 分量。")]
[InputPort("Y", "Y", PortDataType.Float, IsRequired = false, Description = "当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Y 分量。")]
[InputPort("Z", "Z", PortDataType.Float, IsRequired = false, Description = "当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Z 分量。")]
[InputPort("Rx", "Rx", PortDataType.Float, IsRequired = false, Description = "当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Rx 分量。")]
[InputPort("Ry", "Ry", PortDataType.Float, IsRequired = false, Description = "当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Ry 分量。")]
[InputPort("Rz", "Rz", PortDataType.Float, IsRequired = false, Description = "当 SourceAngleFormat 非 Matrix4x4 且未连线 Pose 时的输入 Rz 分量。")]
[OutputPort("PoseMatrix", "目标矩阵", PortDataType.Any, Description = "已转换为 TargetLengthUnit 的 4x4 齐次刚体变换矩阵（System.Numerics.Matrix4x4）。")]
[OutputPort("PoseMatrixJson", "目标矩阵JSON", PortDataType.String, Description = "PoseMatrix 对应的平台标准 4x4 矩阵 JSON 文本。")]
[OutputPort("PoseArray", "6D位姿数组", PortDataType.Any, Description = "转换后的 [X, Y, Z, Rx, Ry, Rz] 双精度数组。")]
[OutputPort("X", "X", PortDataType.Float, Description = "转换到 TargetLengthUnit 后的 X 平移坐标。")]
[OutputPort("Y", "Y", PortDataType.Float, Description = "转换到 TargetLengthUnit 后的 Y 平移坐标。")]
[OutputPort("Z", "Z", PortDataType.Float, Description = "转换到 TargetLengthUnit 后的 Z 平移坐标。")]
[OutputPort("Rx", "Rx", PortDataType.Float, Description = "转换到 TargetAngleFormat 后的 Rx 姿态分量。")]
[OutputPort("Ry", "Ry", PortDataType.Float, Description = "转换到 TargetAngleFormat 后的 Ry 姿态分量。")]
[OutputPort("Rz", "Rz", PortDataType.Float, Description = "转换到 TargetAngleFormat 后的 Rz 姿态分量。")]
[OutputPort("TargetLengthUnit", "目标长度单位", PortDataType.String, Description = "输出长度单位（m 或 mm）。")]
[OutputPort("TargetAngleFormat", "目标姿态格式", PortDataType.String, Description = "输出姿态表示格式名称。")]
[OperatorParam("SourceLengthUnit", "源长度单位", "enum", DefaultValue = PoseConvertCore.DefaultSourceLengthUnit, Options = new[] { "m|米(m)", "mm|毫米(mm)" }, Description = "输入位姿平移坐标当前所处的长度单位。")]
[OperatorParam("TargetLengthUnit", "目标长度单位", "enum", DefaultValue = PoseConvertCore.DefaultTargetLengthUnit, Options = new[] { "m|米(m)", "mm|毫米(mm)" }, Description = "输出位姿平移坐标期望转换至的长度单位。")]
[OperatorParam("SourceAngleFormat", "源姿态格式", "enum", DefaultValue = PoseConvertCore.DefaultSourceAngleFormat, Options = new[] { "Matrix4x4|4x4齐次矩阵", "ZYX_Deg|欧拉角 ZYX (度)", "XYZ_Deg|欧拉角 XYZ (度)", "ZXZ_Deg|欧拉角 ZXZ (度)", "RotVec_Rad|旋转矢量 (弧度)" }, Description = "输入位姿旋转分量的表示格式。")]
[OperatorParam("TargetAngleFormat", "目标姿态格式", "enum", DefaultValue = PoseConvertCore.DefaultTargetAngleFormat, Options = new[] { "Matrix4x4|4x4齐次矩阵", "ZYX_Deg|欧拉角 ZYX (度)", "XYZ_Deg|欧拉角 XYZ (度)", "ZXZ_Deg|欧拉角 ZXZ (度)", "RotVec_Rad|旋转矢量 (弧度)" }, Description = "输出姿态分量 Rx/Ry/Rz 采用的表示格式。")]
public sealed class PoseConvertOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PoseConvert;

    public PoseConvertOperator(ILogger<PoseConvertOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!PoseConvertCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!PoseConvertCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!PoseConvertCore.TryConvert(parameters, inputs, out var computation, out var convertError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(convertError));
        }

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "PoseMatrix", computation.PoseMatrix },
            { "PoseMatrixJson", computation.PoseMatrixJson },
            { "PoseArray", computation.PoseArray },
            { "X", computation.X },
            { "Y", computation.Y },
            { "Z", computation.Z },
            { "Rx", computation.Rx },
            { "Ry", computation.Ry },
            { "Rz", computation.Rz },
            { "TargetLengthUnit", computation.TargetLengthUnit },
            { "TargetAngleFormat", computation.TargetAngleFormat }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return PoseConvertCore.ValidateParameters(@operator);
    }
}
