// PointCorrectionOperator.cs
// 点位刚性补偿算子
// 根据检测点与参考点计算二维刚性补偿及可选点集映射

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 点位刚性补偿算子（2D 平面纠偏）。
/// <para>
/// 适用场景：基于当前检测点/角与示教参考点/角，计算机械手 TCP 或 UVW 对位平台的二维平移与旋转补偿量
/// （<c>CorrectionX/Y/Angle</c>，可选按 <c>PixelSize</c> 换算为 mm），以及批量特征点像素纠偏。
/// </para>
/// <para>
/// 与相近算子的区别：
/// - 若需在视觉流程内部让下游矩形 ROI 跟随像素基准偏移，请使用 <see cref="PositionCorrectionOperator"/>（ROI位姿补偿）；
/// - 若需三维手眼标定坐标链变换、6D 姿态单位转换或机器人引导报文拼装，请分别使用
/// <see cref="HandEyeTransformOperator"/>、<see cref="PoseConvertOperator"/> 与 <see cref="RobotPoseFormatOperator"/>。
/// </para>
/// </summary>
[OperatorMeta(
    DisplayName = "点位刚性补偿",
    Description = "根据检测点/角度与参考点/角度计算像素空间二维刚性补偿量、变换矩阵及可选批量点集纠偏；按 PixelSize 输出 mm 前需确认标定尺度。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "point-correction",
    Keywords = new[] { "correction", "compensation", "robot", "pick place", "pivot", "点位修正" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二维平面刚性位姿纠偏与旋转中心运动学补偿",
    CoreApi = "PointCorrectionCore (TryCompute / NormalizeAngle / double.SinCosPi / TransformPointAnchored)",
    ImplementationStrategy = "严格按 InvariantCulture 与有限数门禁解析实测点/参考点及距离防呆阈值（MaxAllowedDistance）；在 TranslationOnly 模式下物理隔离旋转中心参数并输出纯平移偏差，在 TranslationRotation 模式下按 [-180°, 180°) 严格 IEEE-754 归一化差角（ReferenceAngle - DetectedAngle）与所选旋转中心（Origin / DetectedPoint / ReferencePoint / Custom）求解机构平台平移补偿量 Δt = (ref - C) - R*(det - C) 及全局像素空间 2x3 齐次刚性变换矩阵，并以 DetectedPoint 为局部锚点批量映射可选 TargetPoints 防大坐标灾难性相消。",
    TimeComplexity = "O(1)（单点位姿纠偏）；提供 N 个 TargetPoints 时为 O(N)",
    TypicalLatency = "< 0.05 ms（单点标量与三角函数计算）",
    SpaceComplexity = "O(1)（单点 2x3 矩阵与标量输出）；提供 N 个 TargetPoints 时为 O(N)",
    SuitableUseCases = new[]
    {
        "平面视觉引导（机械手 TCP / UVW 对位平台）中按坐标原点、实测特征点、参考点或自定义旋转中心计算将当前位姿对齐至示教位姿的平移与旋转补偿量。",
        "带最大允许纠偏行程防呆拦截（MaxAllowedDistance）的单点纠偏与多特征点批量像素刚性纠偏（TargetPoints -> CorrectedPoints）。"
    },
    UnsuitableUseCases = new[]
    {
        "图像坐标系与机械手物理坐标系存在旋转夹角、镜像或透视倾斜且尚未完成九点手眼标定的直接物理轴下发。",
        "三维空间六自由度（6-DoF）空间姿态变换补偿。"
    },
    KnownLimitations = new[]
    {
        "RotationCenterMode 默认值为 Origin (0, 0) 以兼容全局齐次变换平移分量；若机械手或 UVW 平台绕吸嘴/法兰/自定义工具中心旋转，请切换为 DetectedPoint、ReferencePoint 或 Custom。",
        "即使 OutputUnit 选为 mm，TransformMatrix 与 CorrectedPoints 仍固定保持像素空间坐标，且 TransformUnit 恒输出 Pixel。"
    }
)]
[OperatorGenerationDependency(typeof(PointCorrectionCore))]
[InputPort("DetectedPoint", "检测点", PortDataType.Point, IsRequired = true, Description = "当前实测特征点像素坐标（支持 Position、OpenCvSharp 点、二维数组/元组、JSON 或含有限数值 X/Y 的字典）。")]
[InputPort("DetectedAngle", "检测角度", PortDataType.Float, IsRequired = false, Description = "当前实测目标旋转角度（单位：°），未连接时默认取 0°（显式传入非有限值时失败关闭）。")]
[InputPort("ReferencePoint", "参考点", PortDataType.Point, IsRequired = true, Description = "示教基准参考点像素坐标（支持 Position、OpenCvSharp 点、二维数组/元组、JSON 或含有限数值 X/Y 的字典）。")]
[InputPort("ReferenceAngle", "Reference Angle", PortDataType.Float, IsRequired = false, Description = "示教基准参考角度（单位：°），未连接时默认取 0°（显式传入非有限值时失败关闭）。")]
[InputPort("RotationCenter", "旋转中心", PortDataType.Point, IsRequired = false, Description = "可选的动态自定义旋转中心像素坐标；在 TranslationRotation 且 RotationCenterMode=Custom 时生效并优先于 RotationCenterX/Y 参数。")]
[InputPort("TargetPoints", "待纠偏点集", PortDataType.PointList, IsRequired = false, Description = "可选的批量待纠偏像素点列表；连接后以 DetectedPoint 为局部锚点应用同一像素刚性变换并输出至 CorrectedPoints。")]
[OutputPort("CorrectionX", "X补偿量", PortDataType.Float, Description = "绕有效旋转中心旋转 CorrectionAngle 后将检测点纠偏至参考点所需的 X 轴平移补偿量（单位由 OutputUnit 决定）。")]
[OutputPort("CorrectionY", "Y补偿量", PortDataType.Float, Description = "绕有效旋转中心旋转 CorrectionAngle 后将检测点纠偏至参考点所需的 Y 轴平移补偿量（单位由 OutputUnit 决定）。")]
[OutputPort("CorrectionAngle", "角度补偿量", PortDataType.Float, Description = "严格归一化到半开区间 [-180°, 180°) 的旋转补偿角度（单位：°，仅平移模式下固定为 0）。")]
[OutputPort("TransformMatrix", "变换矩阵", PortDataType.Any, Description = "将像素空间点 p 刚性映射至 R*(p - DetectedPoint) + ReferencePoint 的全局 2x3 仿射变换矩阵（double[2][3]）。")]
[OutputPort("TransformUnit", "变换矩阵单位", PortDataType.String, Description = "TransformMatrix 所在的坐标空间单位标识，固定输出为 Pixel。")]
[OutputPort("CorrectedPoints", "纠偏后点集", PortDataType.PointList, Description = "对可选输入 TargetPoints 应用像素空间刚性纠偏变换后的二维点列表（List<Position>，未提供 TargetPoints 时为空列表）。")]
[OperatorParam("CorrectionMode", "Correction Mode", "enum", DefaultValue = PointCorrectionCore.DefaultCorrectionMode, Options = new[] { "TranslationOnly|仅平移", "TranslationRotation|平移加旋转" }, Description = "位姿纠偏模式：TranslationOnly 仅计算平移差，TranslationRotation 同时计算旋转与绕指定旋转中心的平移刚性变换。")]
[OperatorParam("OutputUnit", "Output Unit", "enum", DefaultValue = PointCorrectionCore.DefaultOutputUnit, Options = new[] { "Pixel|像素", "mm|毫米" }, Description = "CorrectionX、CorrectionY 及距离防呆阈值的单位：Pixel 为像素，mm 按 PixelSize 换算为毫米。")]
[OperatorParam("PixelSize", "Pixel Size", "double", DefaultValue = PointCorrectionCore.DefaultPixelSize, Min = PointCorrectionCore.MinPixelSize, Max = PointCorrectionCore.MaxPixelSize, Description = "单像素对应的物理毫米当量（单位：mm/px，正有限数），仅在 OutputUnit 为 mm 时生效。")]
[OperatorParam("MaxAllowedDistance", "Max Allowed Distance", "double", DefaultValue = PointCorrectionCore.DefaultMaxAllowedDistance, Min = PointCorrectionCore.MinMaxAllowedDistance, Max = PointCorrectionCore.MaxMaxAllowedDistance, Description = "检测点与参考点间允许的最大安全距离（单位同 OutputUnit）；0 表示不限制，超限则执行报错拦截。")]
[OperatorParam("RotationCenterMode", "Rotation Center Mode", "enum", DefaultValue = PointCorrectionCore.DefaultRotationCenterMode, Options = new[] { "Origin|坐标原点(0,0)", "DetectedPoint|当前检测点", "ReferencePoint|基准参考点", "Custom|自定义旋转中心" }, Description = "TranslationRotation 模式下的旋转中心绑定方式：默认 Origin 保持与全局 2x3 矩阵平移项一致，DetectedPoint/ReferencePoint/Custom 计算绕对应中心先旋转后平移的机构补偿量。")]
[OperatorParam("RotationCenterX", "Rotation Center X", "double", DefaultValue = PointCorrectionCore.DefaultRotationCenterCoordinate, Min = PointCorrectionCore.MinRotationCenterCoordinate, Max = PointCorrectionCore.MaxRotationCenterCoordinate, Description = "未连接 RotationCenter 端口且 RotationCenterMode=Custom 时的自定义旋转中心像素 X 坐标。")]
[OperatorParam("RotationCenterY", "Rotation Center Y", "double", DefaultValue = PointCorrectionCore.DefaultRotationCenterCoordinate, Min = PointCorrectionCore.MinRotationCenterCoordinate, Max = PointCorrectionCore.MaxRotationCenterCoordinate, Description = "未连接 RotationCenter 端口且 RotationCenterMode=Custom 时的自定义旋转中心像素 Y 坐标。")]
[OperatorParameterRule("CorrectionMode", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = PointCorrectionCore.CorrectionModeRequiredReasonCode)]
[OperatorParameterRule("OutputUnit", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = PointCorrectionCore.OutputUnitRequiredReasonCode)]
[OperatorParameterRule(
    "PixelSize",
    DisabledWhenAll = new[] { "OutputUnit!=mm" },
    HiddenWhenAll = new[] { "OutputUnit!=mm" },
    IgnoredWhenAll = new[] { "OutputUnit!=mm" },
    ReasonCode = PointCorrectionCore.PixelSizeOnlyInMillimeterReasonCode)]
[OperatorParameterRule(
    "RotationCenterMode",
    DisabledWhenAll = new[] { "CorrectionMode!=TranslationRotation" },
    HiddenWhenAll = new[] { "CorrectionMode!=TranslationRotation" },
    IgnoredWhenAll = new[] { "CorrectionMode!=TranslationRotation" },
    ReasonCode = PointCorrectionCore.RotationCenterModeOnlyInRotationReasonCode)]
[OperatorParameterRule(
    "RotationCenterX",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAny = new[] { "CorrectionMode!=TranslationRotation", "RotationCenterMode!=Custom" },
    HiddenWhenAny = new[] { "CorrectionMode!=TranslationRotation", "RotationCenterMode!=Custom" },
    IgnoredWhenAny = new[] { "CorrectionMode!=TranslationRotation", "RotationCenterMode!=Custom" },
    SatisfiedByInputPorts = new[] { "RotationCenter" },
    ReasonCode = PointCorrectionCore.CustomRotationCenterRuleReasonCode)]
[OperatorParameterRule(
    "RotationCenterY",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAny = new[] { "CorrectionMode!=TranslationRotation", "RotationCenterMode!=Custom" },
    HiddenWhenAny = new[] { "CorrectionMode!=TranslationRotation", "RotationCenterMode!=Custom" },
    IgnoredWhenAny = new[] { "CorrectionMode!=TranslationRotation", "RotationCenterMode!=Custom" },
    SatisfiedByInputPorts = new[] { "RotationCenter" },
    ReasonCode = PointCorrectionCore.CustomRotationCenterRuleReasonCode)]
public class PointCorrectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PointCorrection;

    public PointCorrectionOperator(ILogger<PointCorrectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!PointCorrectionCore.TryCompute(@operator, inputs, out var computation, out var error, cancellationToken))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(error));
            }

            var output = new Dictionary<string, object>
            {
                { "CorrectionX", computation.CorrectionX },
                { "CorrectionY", computation.CorrectionY },
                { "CorrectionAngle", computation.CorrectionAngle },
                { "TransformMatrix", computation.TransformMatrix },
                { "TransformUnit", computation.TransformUnit },
                { "CorrectedPoints", computation.CorrectedPoints }
            };

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"PointCorrection execution failed: {ex.Message}"));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        PointCorrectionCore.ValidateParameters(@operator);
}
