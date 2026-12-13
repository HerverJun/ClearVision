using System.Numerics;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "手眼标定",
    Description = "根据机器人位姿和标定板位姿求解手眼或简化眼在手外标定。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "hand-eye-calibration",
    Keywords = new[] { "handeye", "robot", "calibration", "AX=XB" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "机器人手眼标定（AX=XB 三维刚体变换求解）",
    CoreApi = "Pose3DSerialization.TryParsePoseList -> HandEyeCalibrationSolver.Solve (Cv2.CalibrateHandEye) -> HandEyeCalibrationValidator.Validate",
    ImplementationStrategy = "解析成对的机器人末端位姿（Matrix4x4）与标定板相机外参位姿，支持眼在手上（Eye-in-Hand）与眼在手外（Eye-to-Hand）两种构型及 Tsai/Park/Horaud/Andreff/Daniilidis 五种求解器，计算三维手眼刚体变换矩阵及逆矩阵，并自动运行一致性验证生成 HTML 诊断报告、补采位姿建议与 HandEye 类型 CalibrationBundleV2。",
    TimeComplexity = "O(N^2)（N 为输入位姿对数量，构建相对运动对并执行线性/四元数/对偶四元数奇异值分解）",
    TypicalLatency = "约 1~5 ms（10~30 组三维位姿对求解与一致性报告生成）",
    SpaceComplexity = "O(N)（存储 N 组 4x4 位姿矩阵与逐样本残差明细）",
    SuitableUseCases = new[] { "机械臂末端搭载相机（眼在手上）或固定相机引导机械臂（眼在手外）的三维空间手眼关系标定。", "标定后直接生成质量评级、HTML 可视化报告与建议验证位姿的调试与交付流程。" },
    UnsuitableUseCases = new[] { "仅在单一平面内做纯平移或绕单一平行轴旋转的退化采集轨迹（AX=XB 旋转子问题秩亏不可解）。", "仅需二维平面像素到机械手 XY 坐标映射且无三维姿态输入的场景（请改用 NPointCalibration 或 TranslationRotationCalibration）。" },
    KnownLimitations = new[] { "要求机器人位姿数与标定板位姿数严格相等且至少包含绕两个非平行轴的有效旋转运动。", "输出 CalibrationBundleV2 的平移单位默认为米（m），输入两个位姿序列的平移量纲必须一致。", "当质量评级为 poor 时生成的标定包 Quality.Accepted 会被标记为 false。" },
    Dependencies = new[] { "OpenCvSharp", "System.Numerics" }
)]
[InputPort("RobotPoses", "机器人位姿列表", PortDataType.Any, IsRequired = true, Description = "机器人基座与末端工具之间的 4x4 齐次变换矩阵序列（支持 Matrix4x4 列表或平台标准 JSON 数组），数量须与标定板位姿一致。")]
[InputPort("CalibrationBoardPoses", "标定板位姿列表", PortDataType.Any, IsRequired = true, Description = "相机坐标系下观测到的标定板 4x4 齐次外参位姿序列，须与机器人位姿按采集时刻一一对应。")]
[OutputPort("CalibrationData", "标定数据", PortDataType.String, Description = "HandEye 类型（Rigid3D 模型）的 CalibrationBundleV2 JSON 字符串，包含 4x4 手眼矩阵、逆矩阵及质量门禁状态。")]
[OutputPort("ReprojectionError", "平均位置误差", PortDataType.Float, Description = "手眼变换一致性校验的平均三维平移残差（单位与输入位姿平移单位一致，通常为 m）。")]
[OutputPort("CalibrationQuality", "标定质量评级", PortDataType.String, Description = "手眼标定一致性等级字符串（如 excellent、good、acceptable、poor），poor 时标定包不通过验收。")]
[OutputPort("MatrixConvention", "矩阵坐标约定", PortDataType.String, Description = "输出手眼变换矩阵的行主序/列主序及源坐标系到目标坐标系变换方向说明。")]
[OutputPort("HtmlReport", "HTML诊断报告", PortDataType.String, Description = "面向工程师展示的完整手眼标定误差分布与诊断 HTML 报告文本。")]
[OutputPort("Suggestions", "优化建议", PortDataType.Any, Description = "针对当前位姿分布、旋转轴覆盖度或误差异常给出的改进建议列表。")]
[OutputPort("SuggestedValidationPoses", "建议验证位姿", PortDataType.String, Description = "推荐用于下一轮独立精度复核的机器人验证位姿 JSON 字符串。")]
[OutputPort("CalibrationAssetId", "标定资产ID", PortDataType.String, Description = "关联的手眼标定资产标识符，用于工程级标定资产归档。")]
[OutputPort("CalibrationAssetCandidate", "可作候选资产", PortDataType.Boolean, Description = "指示本次输出是否具备非空资产 ID 与有效标定内容，可作为候选标定资产保存。")]
[OutputPort("CalibrationContentHash", "标定内容哈希", PortDataType.String, Description = "CalibrationData JSON 内容的 SHA-256 哈希摘要，用于资产幂等比对。")]
[OperatorParam("CalibrationType", "Calibration Type", "enum", DefaultValue = "eye_in_hand", Options = new[] { "eye_in_hand|眼在手上", "eye_to_hand|眼在手外" }, Description = "相机安装构型：eye_in_hand 表示相机固连于机器人末端工具（camera->tool），eye_to_hand 表示相机固定于外部基座（camera->base）。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "TSAI", Options = new[] { "TSAI|Tsai 经典两步法", "PARK|Park 李群对数法", "HORAUD|Horaud 四元数法", "ANDREFF|Andreff 克罗内克积法", "DANIILIDIS|Daniilidis 对偶四元数法" }, Description = "OpenCV 手眼标定方程 AX=XB 求解算法：默认 TSAI 速度最快，DANIILIDIS 旋转与平移联合求解抗噪性更优。")]
[OperatorParam("CameraMatrix", "Camera Matrix", "string", DefaultValue = "", Description = "可选的相机 3x3 内参矩阵序列化字符串（预留辅助元数据参数，核心求解直接消费上游外参位姿列表）。")]
[OperatorParam("DistortionCoeffs", "Distortion Coeffs", "string", DefaultValue = "", Description = "可选的镜头畸变系数序列化字符串（预留辅助元数据参数，标定板外参估计应在送入本算子前完成去畸变）。")]
[OperatorParam("CalibrationAssetId", "Calibration Asset Id", "string", DefaultValue = "", Description = "可选的手眼标定资产唯一标识字符串；配置后同步输出候选资产标记与内容哈希。")]
public sealed class HandEyeCalibrationOperator : OperatorBase
{
    public HandEyeCalibrationOperator(ILogger<HandEyeCalibrationOperator> logger)
        : base(logger)
    {
    }

    public override OperatorType OperatorType => OperatorType.HandEyeCalibration;

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryResolveInputs(inputs, out var robotPoses, out var boardPoses, out var inputError))
        {
            return OperatorExecutionOutput.Failure(inputError);
        }

        var calibrationType = ParseCalibrationType(@operator);
        RobotHandEyeCalibrationResult result;
        try
        {
            result = await RunCpuBoundWork(
                () => HandEyeCalibrationSolver.Solve(robotPoses, boardPoses, calibrationType, ParseMethod(@operator)),
                cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Hand-eye calibration failed.");
            return OperatorExecutionOutput.Failure($"Hand-eye calibration failed: {ex.Message}");
        }

        if (!result.Success)
        {
            return OperatorExecutionOutput.Failure(result.ErrorMessage ?? "Hand-eye calibration failed.");
        }

        var calibrationData = CalibrationBundleV2Json.Serialize(CreateCalibrationBundle(result, robotPoses.Count, calibrationType));
        var output = new Dictionary<string, object>
        {
            ["CalibrationData"] = calibrationData,
            ["ReprojectionError"] = result.Validation.MeanError,
            ["CalibrationQuality"] = result.Validation.Quality,
            ["MatrixConvention"] = result.MatrixConvention,
            ["HtmlReport"] = result.Validation.HtmlReport,
            ["Suggestions"] = result.Validation.Suggestions,
            ["SuggestedValidationPoses"] = result.Validation.SuggestedValidationPosesJson
        };
        CalibrationAssetCandidateOutput.AddTo(
            output,
            GetStringParam(@operator, "CalibrationAssetId", string.Empty),
            calibrationData);

        return OperatorExecutionOutput.Success(output);
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        try
        {
            _ = ParseCalibrationType(@operator);
            _ = ParseMethod(@operator);
            return ValidationResult.Valid();
        }
        catch (Exception ex)
        {
            return ValidationResult.Invalid(ex.Message);
        }
    }

    internal static bool TryResolveInputs(
        Dictionary<string, object>? inputs,
        out List<Matrix4x4> robotPoses,
        out List<Matrix4x4> boardPoses,
        out string error)
    {
        robotPoses = new List<Matrix4x4>();
        boardPoses = new List<Matrix4x4>();
        error = string.Empty;

        if (inputs == null)
        {
            error = "RobotPoses and CalibrationBoardPoses are required.";
            return false;
        }

        if (!inputs.TryGetValue("RobotPoses", out var robotPoseObj) ||
            !Pose3DSerialization.TryParsePoseList(robotPoseObj, out robotPoses, out error))
        {
            return false;
        }

        if (!inputs.TryGetValue("CalibrationBoardPoses", out var boardPoseObj) ||
            !Pose3DSerialization.TryParsePoseList(boardPoseObj, out boardPoses, out error))
        {
            return false;
        }

        if (robotPoses.Count != boardPoses.Count)
        {
            error = "Robot pose count must match calibration board pose count.";
            return false;
        }

        return true;
    }

    internal static RobotHandEyeCalibrationType ParseCalibrationType(Operator @operator)
    {
        return GetCalibrationType(GetStringParamStatic(@operator, "CalibrationType", "eye_in_hand"));
    }

    internal static HandEyeCalibrationMethod ParseMethod(Operator @operator)
    {
        var raw = GetStringParamStatic(@operator, "Method", "TSAI");
        if (Enum.TryParse<HandEyeCalibrationMethod>(raw, true, out var method))
        {
            return method;
        }

        throw new InvalidOperationException("Method must be TSAI, PARK, HORAUD, ANDREFF or DANIILIDIS.");
    }

    internal static RobotHandEyeCalibrationType GetCalibrationType(string raw)
    {
        return raw.Trim().ToLowerInvariant() switch
        {
            "eye_in_hand" => RobotHandEyeCalibrationType.EyeInHand,
            "eye_to_hand" => RobotHandEyeCalibrationType.EyeToHand,
            _ => throw new InvalidOperationException("CalibrationType must be 'eye_in_hand' or 'eye_to_hand'.")
        };
    }

    private static CalibrationBundleV2 CreateCalibrationBundle(
        RobotHandEyeCalibrationResult result,
        int sampleCount,
        RobotHandEyeCalibrationType calibrationType)
    {
        var accepted = !string.Equals(result.Validation.Quality, "poor", StringComparison.OrdinalIgnoreCase);
        var diagnostics = new List<string>
        {
            $"quality={result.Validation.Quality}",
            $"method={result.Method}",
            $"calibration_type={calibrationType}"
        };
        diagnostics.AddRange(result.Validation.Suggestions.Take(3));

        return new CalibrationBundleV2
        {
            CalibrationKind = CalibrationKindV2.HandEye,
            TransformModel = TransformModelV2.Rigid3D,
            SourceFrame = "camera",
            TargetFrame = calibrationType == RobotHandEyeCalibrationType.EyeInHand ? "tool" : "base",
            Unit = "m",
            Transform3D = new CalibrationTransform3DV2
            {
                Model = TransformModelV2.Rigid3D,
                Matrix = CalibrationBundleV2PoseHelpers.ToJaggedMatrix4x4(result.HandEyeMatrix),
                InverseMatrix = CalibrationBundleV2PoseHelpers.ToJaggedMatrix4x4(result.InverseHandEyeMatrix)
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = accepted,
                MeanError = result.Validation.MeanError,
                MaxError = result.Validation.MaxError,
                InlierCount = sampleCount,
                TotalSampleCount = sampleCount,
                Diagnostics = diagnostics
            },
            ProducerOperator = nameof(HandEyeCalibrationOperator)
        };
    }

    private static string GetStringParamStatic(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null)
        {
            return defaultValue;
        }

        return Convert.ToString(parameter.Value, System.Globalization.CultureInfo.InvariantCulture) ?? defaultValue;
    }
}
