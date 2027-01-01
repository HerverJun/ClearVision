// PositionCorrectionOperator.cs
// ROI 位姿补偿算子
// 基于像素偏差对 ROI 坐标执行位姿补偿

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// ROI 位姿补偿算子（像素空间）。
/// <para>
/// 适用场景：专用于视觉流程内部，根据当前参考点与示教基准点的像素偏差，计算轴对齐 ROI 起点跟随补偿后的整数像素坐标
/// （<c>CorrectedX/CorrectedY</c>）及 2x3 像素仿射变换矩阵，供下游裁剪、测量或缺陷检测节点跟随定位目标。
/// </para>
/// <para>
/// 与相近算子的区别：
/// - 本算子输出严格限定于像素空间，不应直接作为物理世界机械手补偿量下发；
/// - 若需计算带旋转中心（Origin/DetectedPoint/ReferencePoint/Custom）及物理毫米换算的二维对位补偿量，请使用 <see cref="PointCorrectionOperator"/>；
/// - 若需完整 3D 手眼坐标变换与机器人引导输出，请使用 <see cref="HandEyeTransformOperator"/> 与 <see cref="RobotPoseFormatOperator"/>。
/// </para>
/// </summary>
[OperatorMeta(
    DisplayName = "ROI位姿补偿（像素）",
    Description = "根据参考点与基准点的像素偏差，对 ROI 坐标执行平移或平移旋转补偿并输出变换信息；作为物理世界补偿使用前需先完成标定。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "position",
    Keywords = new[] { "position correction", "roi offset", "translation", "rotation", "位置修正" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "像素空间 ROI 跟随位姿补偿",
    CoreApi = "PositionCorrectionCore (TryCompute / NormalizeAngle / double.SinCosPi / TryBuildRigidTransformMatrix / TryRoundCoordinateToInt32)",
    ImplementationStrategy = "严格以 InvariantCulture 与有限数门禁解析必填点（ReferencePoint、BasePoint）及可选 ROI 起点（RoiX、RoiY）；在 Translation 模式下彻底隔离隐藏的角度参数并叠加 (ReferencePoint - BasePoint) 纯平移偏差，在 TranslationRotation 模式下按 [-180°, 180°) 归一化差角（ReferenceAngle - CurrentAngle）通过 double.SinCosPi 围绕 BasePoint 旋转局部向量后再平移至 ReferencePoint，经 Int32 溢出保护取整后输出跟随像素坐标、精确浮点实际位移与 2x3 刚性矩阵。",
    TimeComplexity = "O(1)（常数级二维刚性坐标变换）",
    TypicalLatency = "< 0.05 ms（纯托管标量几何运算）",
    SpaceComplexity = "O(1)（仅 2x3 矩阵与标量输出）",
    SuitableUseCases = new[]
    {
        "上游定位算子检出当前帧特征点后，驱动下游轴对齐裁剪/测量 ROI 起点跟随平移或旋转偏移。",
        "在像素坐标系内构造绕基准点旋转并平移至当前特征点的 2x3 刚性跟随变换矩阵。"
    },
    UnsuitableUseCases = new[]
    {
        "需要同时输出带旋转角度的斜矩形 ROI（SearchRegion 字典结构）供卡尺/测量算子消费的场景（应优先使用 ROI位姿变换 RoiTransform 算子）。",
        "未经相机与手眼标定的机械手物理坐标直接补偿。"
    },
    KnownLimitations = new[]
    {
        "注意角度定义：旋转角 Angle = NormalizeAngle(ReferenceAngle - CurrentAngle)，归一化至半开区间 [-180°, 180°)，请确认示教角与当前实测角的绑定关系。",
        "CorrectedX 与 CorrectedY 按银行家舍入（MidpointRounding.ToEven）取整为 Int32 像素坐标（越出 Int32 范围时失败关闭），亚像素位移请读取 AppliedOffsetX/Y 或 TransformMatrix。"
    }
)]
[OperatorGenerationDependency(typeof(PositionCorrectionCore))]
[InputPort("ReferencePoint", "当前参考点", PortDataType.Point, IsRequired = true, Description = "当前帧定位到的目标参考点像素坐标（支持 Position、OpenCvSharp 点、二维元组/数组、含 X/Y 的字典/JSON 或 InvariantCulture 'x,y' 文本）。")]
[InputPort("BasePoint", "基准点", PortDataType.Point, IsRequired = true, Description = "模板示教阶段记录的基准特征点像素坐标，同时作为旋转补偿的旋转中心。")]
[InputPort("RoiX", "ROI起点X", PortDataType.Integer, IsRequired = false, Description = "示教阶段原始 ROI 左上角或锚点的 X 像素坐标，未连接时默认取 0（显式传入非法或非有限值时失败关闭）。")]
[InputPort("RoiY", "ROI起点Y", PortDataType.Integer, IsRequired = false, Description = "示教阶段原始 ROI 左上角或锚点的 Y 像素坐标，未连接时默认取 0（显式传入非法或非有限值时失败关闭）。")]
[OutputPort("CorrectedX", "补偿后X", PortDataType.Integer, Description = "经平移或平移旋转刚性补偿后四舍五入的 ROI X 像素坐标（单位：px，含 Int32 范围溢出保护）。")]
[OutputPort("CorrectedY", "补偿后Y", PortDataType.Integer, Description = "经平移或平移旋转刚性补偿后四舍五入的 ROI Y 像素坐标（单位：px，含 Int32 范围溢出保护）。")]
[OutputPort("OffsetX", "基准偏移X", PortDataType.Float, Description = "当前参考点相对基准点的纯平移 X 像素偏差（ReferencePoint.X - BasePoint.X，单位：px）。")]
[OutputPort("OffsetY", "基准偏移Y", PortDataType.Float, Description = "当前参考点相对基准点的纯平移 Y 像素偏差（ReferencePoint.Y - BasePoint.Y，单位：px）。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "实际应用的归一化旋转补偿角度（ReferenceAngle - CurrentAngle，单位：°，范围 [-180, 180)）。")]
[OutputPort("AppliedOffsetX", "实际应用偏移X", PortDataType.Float, Description = "含旋转效应后 ROI 坐标实际发生的 X 总位移量（精确未取整浮点位移 ExactCorrectedX - RoiX，单位：px）。")]
[OutputPort("AppliedOffsetY", "实际应用偏移Y", PortDataType.Float, Description = "含旋转效应后 ROI 坐标实际发生的 Y 总位移量（精确未取整浮点位移 ExactCorrectedY - RoiY，单位：px）。")]
[OutputPort("TransformMatrix", "变换矩阵", PortDataType.Any, Description = "从示教基准坐标系变换到当前参考坐标系的像素空间 2x3 刚性变换矩阵（double[2][3]）。")]
[OutputPort("RotationCenter", "旋转中心", PortDataType.Point, Description = "执行刚性旋转补偿所围绕的中心点像素坐标（即输入 BasePoint）。")]
[OutputPort("CompensationMode", "补偿模式", PortDataType.String, Description = "本次执行实际采用的规范化位姿补偿模式标识字符串（Translation 或 TranslationRotation）。")]
[OperatorParam("CorrectionMode", "Correction Mode", "enum", DefaultValue = PositionCorrectionCore.DefaultCorrectionMode, Options = new[] { "Translation|仅平移", "TranslationRotation|平移加旋转" }, Description = "ROI 跟随补偿模式：Translation 仅叠加平移偏移，TranslationRotation 绕基准点旋转后再平移。")]
[OperatorParam("ReferenceAngle", "Reference Angle", "double", DefaultValue = PositionCorrectionCore.DefaultReferenceAngle, Min = PositionCorrectionCore.MinAngleParameterDegrees, Max = PositionCorrectionCore.MaxAngleParameterDegrees, Description = "用于计算旋转差（ReferenceAngle - CurrentAngle）的目标角度参数（单位：°，-360~360，仅在 TranslationRotation 模式下生效）。")]
[OperatorParam("CurrentAngle", "Current Angle", "double", DefaultValue = PositionCorrectionCore.DefaultCurrentAngle, Min = PositionCorrectionCore.MinAngleParameterDegrees, Max = PositionCorrectionCore.MaxAngleParameterDegrees, Description = "用于计算旋转差（ReferenceAngle - CurrentAngle）的起始角度参数（单位：°，-360~360，仅在 TranslationRotation 模式下生效，运行期可被 BaseAngle / CurrentAngle 输入覆盖）。")]
[OperatorParameterRule("CorrectionMode", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = PositionCorrectionCore.CorrectionModeRequiredReasonCode)]
[OperatorParameterRule(
    "ReferenceAngle",
    DisabledWhenAll = new[] { "CorrectionMode!=TranslationRotation" },
    HiddenWhenAll = new[] { "CorrectionMode!=TranslationRotation" },
    IgnoredWhenAll = new[] { "CorrectionMode!=TranslationRotation" },
    ReasonCode = PositionCorrectionCore.RotationParamsOnlyInTranslationRotationReasonCode)]
[OperatorParameterRule(
    "CurrentAngle",
    DisabledWhenAll = new[] { "CorrectionMode!=TranslationRotation" },
    HiddenWhenAll = new[] { "CorrectionMode!=TranslationRotation" },
    IgnoredWhenAll = new[] { "CorrectionMode!=TranslationRotation" },
    ReasonCode = PositionCorrectionCore.RotationParamsOnlyInTranslationRotationReasonCode)]
public class PositionCorrectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PositionCorrection;

    public PositionCorrectionOperator(ILogger<PositionCorrectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!PositionCorrectionCore.TryCompute(@operator, inputs, out var computation, out var error))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(error));
        }

        var output = new Dictionary<string, object>
        {
            { "CorrectedX", computation.CorrectedX },
            { "CorrectedY", computation.CorrectedY },
            { "OffsetX", computation.OffsetX },
            { "OffsetY", computation.OffsetY },
            { "Angle", computation.Angle },
            { "AppliedOffsetX", computation.AppliedOffsetX },
            { "AppliedOffsetY", computation.AppliedOffsetY },
            { "TransformMatrix", computation.TransformMatrix },
            { "RotationCenter", computation.RotationCenter },
            { "CompensationMode", computation.CanonicalCompensationMode }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        PositionCorrectionCore.ValidateParameters(@operator);
}
