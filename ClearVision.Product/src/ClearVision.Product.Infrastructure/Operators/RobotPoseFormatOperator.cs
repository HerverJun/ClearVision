using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 通用工业机器人 6D 位姿格式化算子。
/// 负责将视觉/手眼输出的 6D 位姿与请求序号 Seq 拼装为 CSV/JSON/自定义报文，
/// 并在定位失败时强制输出安全 NG 报文且透传 Seq 以防止机械手复用旧帧坐标。
/// </summary>
[OperatorMeta(
    DisplayName = "机器人位姿格式化",
    Description = "将 6D 位姿与请求序号 Seq 格式化为 CSV/JSON/自定义机器人引导报文，定位失败时自动输出安全 NG 应答。",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "robot-pose-format",
    Keywords = new[] { "robot", "pose", "format", "csv", "json", "seq", "tcp", "guidance", "机器人位姿" },
    Version = "1.0.0"
)]
[AlgorithmInfo(
    Name = "工业机器人 6D 位姿报文拼装与失败安全应答",
    CoreApi = "RobotPoseFormatCore（Seq 透传/分隔符提取 + InvariantCulture 固定精度格式化 + 失败安全 NG 模板）",
    ImplementationStrategy = "对声明输入端口执行大小写不敏感归一化并优先读取 Seq，若未连线则按 SeqDelimiter 与 SeqTokenIndex 从 RequestRawText（如 TRIG,1024）零代码提取 Seq；RequireSeq=true（默认）时若无有效非空 Seq 则直接阻断输出；当 IsSuccess=false 或未提供有效成功标志时，忽略位姿数值并按 FailureReplyTemplate 强制输出带 Seq 的安全 NG 报文；当 IsSuccess=true 时按 PoseMode 严格校验位姿完整度（Pose6D 要求 6 轴输入齐全，Planar2D 要求 X/Y 齐全且其余被输出轴具备输入或显式 Fixed* 参数），绝不将缺失输入静默补零为有效 OK 运动报文。",
    TimeComplexity = "O(L)，L 为模板与请求报文长度",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(L)",
    SuitableUseCases = new[]
    {
        "配合 TcpCommunication 算子搭建通用工业机器人视觉引导闭环（触发报文提取 Seq -> 定位/手眼转换 -> 组装 OK/NG 报文回传）。",
        "需要固定小数位精度并防止定位失败时复用上一帧位姿的产线防呆场景。"
    },
    UnsuitableUseCases = new[]
    {
        "发送或解析厂商专有二进制工业机器人协议帧（本算子面向文本型 TCP/串口/PLC 字符串报文）。",
        "执行坐标系变换或长度/姿态单位换算（请先使用 HandEyeTransform 与 PoseConvert）。"
    },
    KnownLimitations = new[]
    {
        "IsSuccess 未连线时按 Fail-Safe 策略默认视作 false 并输出 FailureReplyTemplate。",
        "默认 RequireSeq=true 与 PoseMode=Pose6D（Fail-Closed）：缺少有效 Seq 或缺失任一必需位姿轴时算子直接报错，严禁生成默认零坐标 OK 报文；二维引导请显式切换 PoseMode=Planar2D 并配置固定轴值或自定义 2D 模板。",
        "JSON 模式在 IsSuccess=false 时仍按 FailureReplyTemplate 输出，如需 JSON 格式失败报文请同步修改 FailureReplyTemplate。"
    }
)]
[OperatorGenerationDependency(typeof(RobotPoseFormatCore))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[OperatorGenerationDependency(typeof(OperatorValueConverter))]
[OperatorGenerationDependency(typeof(Pose3DRotationMath))]
[OperatorGenerationDependency(typeof(Pose3DInputParser))]
[InputPort("IsSuccess", "定位成功", PortDataType.Boolean, IsRequired = true, Description = "本次视觉定位是否成功；为 false 时强制输出 FailureReplyTemplate 安全应答报文。")]
[InputPort("Seq", "请求序号", PortDataType.Any, IsRequired = false, Description = "上游提取的帧序号/握手 ID；未连线时将尝试按 SeqDelimiter/SeqTokenIndex 从 RequestRawText 提取。")]
[InputPort("RequestRawText", "原始请求报文", PortDataType.String, IsRequired = false, Description = "上游接收的原始触发报文（如 TRIG,1024），未连接 Seq 端口时用于零代码提取 Seq。")]
[InputPort("X", "X", PortDataType.Float, IsRequired = false, Description = "目标 X 坐标数值（定位成功时按 Precision 格式化）。")]
[InputPort("Y", "Y", PortDataType.Float, IsRequired = false, Description = "目标 Y 坐标数值（定位成功时按 Precision 格式化）。")]
[InputPort("Z", "Z", PortDataType.Float, IsRequired = false, Description = "目标 Z 坐标数值（定位成功时按 Precision 格式化）。")]
[InputPort("Rx", "Rx", PortDataType.Float, IsRequired = false, Description = "目标 Rx 姿态分量数值（定位成功时按 Precision 格式化）。")]
[InputPort("Ry", "Ry", PortDataType.Float, IsRequired = false, Description = "目标 Ry 姿态分量数值（定位成功时按 Precision 格式化）。")]
[InputPort("Rz", "Rz", PortDataType.Float, IsRequired = false, Description = "目标 Rz 姿态分量数值（定位成功时按 Precision 格式化）。")]
[OutputPort("FormattedText", "格式化报文", PortDataType.String, Description = "最终待发送的机器人引导报文文本（成功为位姿报文，失败为安全 NG 报文）。")]
[OutputPort("Seq", "序号", PortDataType.String, Description = "透传或提取得到的请求序号字符串（用于防旧帧复用校验）。")]
[OutputPort("IsSuccess", "是否成功", PortDataType.Boolean, Description = "本次格式化输出是否为有效定位结果（false 表示已输出安全 NG 报文）。")]
[OperatorParam("TemplateMode", "模板模式", "enum", DefaultValue = RobotPoseFormatCore.DefaultTemplateMode, Options = new[] { "CSV|CSV逗号报文", "JSON|JSON对象报文", "Custom|自定义模板" }, Description = "成功定位时的报文格式：CSV 输出 {Seq},OK,{X},{Y},{Z},{Rx},{Ry},{Rz}；JSON 输出结构化 JSON；Custom 使用 CustomTemplate。")]
[OperatorParam("PoseMode", "引导维度模式", "enum", DefaultValue = RobotPoseFormatCore.DefaultPoseMode, Options = new[] { "Pose6D|完整6D引导", "Planar2D|平面2D引导(固定轴)" }, Description = "Pose6D 要求 X/Y/Z/Rx/Ry/Rz 六轴全部有效输入；Planar2D 要求 X/Y 必选输入，其余输出轴需连线或显式配置固定轴值。")]
[OperatorParam("RequireSeq", "强制有效序号", "bool", DefaultValue = true, IsRequired = false, Description = "为 true（默认）时要求提供或提取到非空 Seq，缺失时直接报错阻断输出，防止机器人侧无法防旧周期复用。")]
[OperatorParam("FixedZ", "固定 Z 值", "string", DefaultValue = "", IsRequired = false, Description = "Planar2D 模式下当 Z 端口未连线时使用的显式固定 Z 数值（留空表示不允许静默补零）。")]
[OperatorParam("FixedRx", "固定 Rx 值", "string", DefaultValue = "", IsRequired = false, Description = "Planar2D 模式下当 Rx 端口未连线时使用的显式固定 Rx 数值（留空表示不允许静默补零）。")]
[OperatorParam("FixedRy", "固定 Ry 值", "string", DefaultValue = "", IsRequired = false, Description = "Planar2D 模式下当 Ry 端口未连线时使用的显式固定 Ry 数值（留空表示不允许静默补零）。")]
[OperatorParam("FixedRz", "固定 Rz 值", "string", DefaultValue = "", IsRequired = false, Description = "Planar2D 模式下当 Rz 端口未连线时使用的显式固定 Rz 数值（留空表示不允许静默补零）。")]
[OperatorParam("CustomTemplate", "自定义模板", "string", DefaultValue = RobotPoseFormatCore.DefaultCustomTemplate, Description = "Custom 模式下的报文模板，支持 {Seq}、{Status}、{IsSuccess}、{X}~{Rz} 及格式符（如 {X:F2}）。")]
[OperatorParam("Precision", "小数精度", "int", DefaultValue = RobotPoseFormatCore.DefaultPrecision, Min = RobotPoseFormatCore.MinPrecision, Max = RobotPoseFormatCore.MaxPrecision, Description = "位姿数值小数位数（0..6，默认 3）。")]
[OperatorParam("FailureReplyTemplate", "失败安全报文模板", "string", DefaultValue = RobotPoseFormatCore.DefaultFailureReplyTemplate, Description = "IsSuccess=false 时强制输出的安全应答报文模板（默认 {Seq},NG,0,0,0,0,0,0）。")]
[OperatorParam("RequestRawText", "默认原始报文", "string", DefaultValue = "", IsRequired = false, Description = "未连接 RequestRawText 输入端口时的备用原始触发文本（用于测试或静态配置提取 Seq）。")]
[OperatorParam("SeqDelimiter", "Seq 分隔符", "string", DefaultValue = RobotPoseFormatCore.DefaultSeqDelimiter, IsRequired = false, Description = "从 RequestRawText 提取 Seq 时使用的分隔符（默认逗号 ','）。")]
[OperatorParam("SeqTokenIndex", "Seq 字段索引", "int", DefaultValue = RobotPoseFormatCore.DefaultSeqTokenIndex, Min = 0, Max = 64, IsRequired = false, Description = "按 SeqDelimiter 分割 RequestRawText 后读取的 0 基字段下标（默认 1，对应 TRIG,1024 中的 1024）。")]
[OperatorParameterRule(
    "CustomTemplate",
    DisabledWhenAll = new[] { "TemplateMode!=Custom" },
    HiddenWhenAll = new[] { "TemplateMode!=Custom" },
    IgnoredWhenAll = new[] { "TemplateMode!=Custom" },
    ReasonCode = "ROBOT_POSE_FORMAT_CUSTOM_TEMPLATE_ONLY")]
[OperatorParameterRule(
    "FixedZ",
    DisabledWhenAll = new[] { "PoseMode!=Planar2D" },
    HiddenWhenAll = new[] { "PoseMode!=Planar2D" },
    IgnoredWhenAll = new[] { "PoseMode!=Planar2D" },
    ReasonCode = "ROBOT_POSE_FORMAT_PLANAR2D_FIXED_AXIS")]
[OperatorParameterRule(
    "FixedRx",
    DisabledWhenAll = new[] { "PoseMode!=Planar2D" },
    HiddenWhenAll = new[] { "PoseMode!=Planar2D" },
    IgnoredWhenAll = new[] { "PoseMode!=Planar2D" },
    ReasonCode = "ROBOT_POSE_FORMAT_PLANAR2D_FIXED_AXIS")]
[OperatorParameterRule(
    "FixedRy",
    DisabledWhenAll = new[] { "PoseMode!=Planar2D" },
    HiddenWhenAll = new[] { "PoseMode!=Planar2D" },
    IgnoredWhenAll = new[] { "PoseMode!=Planar2D" },
    ReasonCode = "ROBOT_POSE_FORMAT_PLANAR2D_FIXED_AXIS")]
[OperatorParameterRule(
    "FixedRz",
    DisabledWhenAll = new[] { "PoseMode!=Planar2D" },
    HiddenWhenAll = new[] { "PoseMode!=Planar2D" },
    IgnoredWhenAll = new[] { "PoseMode!=Planar2D" },
    ReasonCode = "ROBOT_POSE_FORMAT_PLANAR2D_FIXED_AXIS")]
[OperatorParameterRule(
    "RequestRawText",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "RequestRawText" },
    ReasonCode = "ROBOT_POSE_FORMAT_REQUEST_RAW_TEXT")]
public sealed class RobotPoseFormatOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RobotPoseFormat;

    public RobotPoseFormatOperator(ILogger<RobotPoseFormatOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!RobotPoseFormatCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!RobotPoseFormatCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!RobotPoseFormatCore.TryFormat(parameters, inputs, out var result, out var formatError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(formatError));
        }

        Logger.LogDebug("[RobotPoseFormat] Mode={Mode}, Seq={Seq}, IsSuccess={IsSuccess}",
            parameters.TemplateMode, result.Seq, result.IsSuccess);

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "FormattedText", result.FormattedText },
            { "Seq", result.Seq },
            { "IsSuccess", result.IsSuccess }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return RobotPoseFormatCore.ValidateParameters(@operator);
    }
}
