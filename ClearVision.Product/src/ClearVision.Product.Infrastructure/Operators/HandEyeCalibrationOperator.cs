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
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "机器人手眼标定（AX=XB 三维刚体变换求解）",
    CoreApi = "HandEyeCalibrationCore (SE(3) Rigid Guard & Trajectory Motion Gate) -> HandEyeCalibrationSolver.Solve (Cv2.CalibrateHandEye + SO(3) Post-Verification) -> HandEyeCalibrationValidator.Validate",
    ImplementationStrategy = "严格按 InvariantCulture（无千分位歧义、拒绝布尔与非有限数）解析配置参数与多格式三维位姿（Matrix4x4、4x4/16 元素数组、字典与 CalibrationBundleV2），对全部输入位姿强制执行 SE(3) 刚体正交性与 det(R)=+1 右手系校验，前置拦截纯平移、单轴平行旋转及 AX=XB 旋转迹失配退化轨迹；支持眼在手上（Eye-in-Hand）与眼在手外（Eye-to-Hand）双构型及 Tsai/Park/Horaud/Andreff/Daniilidis 五种求解器，对输出变换执行 SO(3) 正交化与可逆性后置复核，自动生成 HTML 诊断报告、补采位姿建议与 HandEye 类型 CalibrationBundleV2。",
    TimeComplexity = "O(N^2)（N 为输入位姿对数量，构建相对运动对执行多轴旋转秩校验并求解 AX=XB）",
    TypicalLatency = "约 1~5 ms（10~30 组三维位姿对校验、求解与一致性报告生成）",
    SpaceComplexity = "O(N^2)（存储 N 组 4x4 双精度刚体位姿矩阵、相对运动对及逐样本残差明细）",
    SuitableUseCases = new[] { "机械臂末端搭载相机（眼在手上）或固定相机引导机械臂（眼在手外）的三维空间手眼关系标定。", "标定后直接生成质量评级、HTML 可视化报告与建议验证位姿的调试与交付流程。" },
    UnsuitableUseCases = new[] { "仅在单一平面内做纯平移或绕单一平行轴旋转的退化采集轨迹（AX=XB 旋转与平移子问题秩亏不可解，前置门禁直接失败关闭）。", "仅需二维平面像素到机械手 XY 坐标映射且无三维姿态输入的场景（请改用 NPointCalibration 或 TranslationRotationCalibration）。" },
    KnownLimitations = new[] { "要求机器人位姿数与标定板位姿数严格相等（>=3 组），全部满足 SE(3) 右手刚体正交约束且至少包含两组绕非平行轴（夹角 >= 3°、旋转角 >= 1°）的有效旋转运动。", "输出 CalibrationBundleV2 的平移单位默认为米（m），输入两个位姿序列的平移量纲必须一致。", "当质量评级为 poor 时生成的标定包 Quality.Accepted 会被标记为 false。" },
    Dependencies = new[] { "OpenCvSharp", "System.Numerics" }
)]
[OperatorGenerationDependency(typeof(HandEyeCalibrationCore))]
[OperatorGenerationDependency(typeof(HandEyeCalibrationSolver))]
[OperatorGenerationDependency(typeof(HandEyeCalibrationValidator))]
[OperatorGenerationDependency(typeof(Pose3DSerialization))]
[OperatorGenerationDependency(typeof(CalibrationAssetCandidateOutput))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Json))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2PoseHelpers))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2))]
[InputPort("RobotPoses", "机器人位姿列表", PortDataType.Any, IsRequired = true, Description = "机器人基座与末端工具之间的 4x4 齐次刚体变换矩阵序列（支持 Matrix4x4 列表、4x4/16元素 JSON 数组或字典），数量须与标定板位姿一致且满足 SE(3) 正交约束。")]
[InputPort("CalibrationBoardPoses", "标定板位姿列表", PortDataType.Any, IsRequired = true, Description = "相机坐标系下观测到的标定板 4x4 齐次刚体外参位姿序列，须与机器人位姿按采集时刻一一对应且满足 SE(3) 正交约束。")]
[OutputPort("CalibrationData", "标定数据", PortDataType.String, Description = "HandEye 类型（Rigid3D 模型）的 CalibrationBundleV2 JSON 字符串，包含 4x4 手眼矩阵、逆矩阵及质量门禁状态。")]
[OutputPort("ReprojectionError", "平均位置误差", PortDataType.Float, Description = "手眼变换一致性校验的平均三维平移残差（单位与输入位姿平移单位一致，通常为 m）。")]
[OutputPort("CalibrationQuality", "标定质量评级", PortDataType.String, Description = "手眼标定一致性等级字符串（如 good、fair、poor），poor 时标定包不通过验收。")]
[OutputPort("MatrixConvention", "矩阵坐标约定", PortDataType.String, Description = "输出手眼变换矩阵的行主序/列主序及源坐标系到目标坐标系变换方向说明。")]
[OutputPort("HtmlReport", "HTML诊断报告", PortDataType.String, Description = "面向工程师展示的完整手眼标定误差分布与诊断 HTML 报告文本。")]
[OutputPort("Suggestions", "优化建议", PortDataType.Any, Description = "针对当前位姿分布、旋转轴覆盖度或误差异常给出的改进建议列表。")]
[OutputPort("SuggestedValidationPoses", "建议验证位姿", PortDataType.String, Description = "推荐用于下一轮独立精度复核的机器人验证位姿 JSON 字符串。")]
[OutputPort("CalibrationAssetId", "标定资产ID", PortDataType.String, Description = "关联的手眼标定资产标识符，用于工程级标定资产归档。")]
[OutputPort("CalibrationAssetCandidate", "可作候选资产", PortDataType.Boolean, Description = "指示本次输出是否具备非空资产 ID 与有效标定内容，可作为候选标定资产保存。")]
[OutputPort("CalibrationContentHash", "标定内容哈希", PortDataType.String, Description = "CalibrationData JSON 内容的 SHA-256 哈希摘要，用于资产幂等比对。")]
[OperatorParam("CalibrationType", "Calibration Type", "enum", DefaultValue = HandEyeCalibrationCore.DefaultCalibrationType, Options = new[] { "eye_in_hand|眼在手上", "eye_to_hand|眼在手外" }, Description = "相机安装构型：eye_in_hand 表示相机固连于机器人末端工具（camera->tool），eye_to_hand 表示相机固定于外部基座（camera->base）。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = HandEyeCalibrationCore.DefaultMethod, Options = new[] { "TSAI|Tsai 经典两步法", "PARK|Park 李群对数法", "HORAUD|Horaud 四元数法", "ANDREFF|Andreff 克罗内克积法", "DANIILIDIS|Daniilidis 对偶四元数法" }, Description = "OpenCV 手眼标定方程 AX=XB 求解算法：默认 TSAI 速度最快，PARK/DANIILIDIS 旋转与平移抗噪性更优（仅接受明确枚举名）。")]
[OperatorParam("CameraMatrix", "Camera Matrix", "string", DefaultValue = "", Description = "可选的相机 3x3 内参矩阵序列化字符串（为空忽略；非空时严格校验 3x3 有限内参矩阵合法性）。")]
[OperatorParam("DistortionCoeffs", "Distortion Coeffs", "string", DefaultValue = "", Description = "可选的镜头畸变系数序列化字符串（为空忽略；非空时严格校验 0/4/5/8/12/14 维有限畸变系数向量合法性）。")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!HandEyeCalibrationCore.TryParseParameters(@operator, out var parsedParams, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        if (!HandEyeCalibrationCore.TryResolvePoseInputs(inputs, out var coreRobotPoses, out var coreBoardPoses, out var inputError))
        {
            return OperatorExecutionOutput.Failure(inputError);
        }

        if (!HandEyeCalibrationCore.TryAnalyzeTrajectoryMotion(
                coreRobotPoses,
                coreBoardPoses,
                parsedParams.Configuration,
                out _,
                out var motionError))
        {
            return OperatorExecutionOutput.Failure(motionError);
        }

        if (!TryConvertToMatrix4x4List(coreRobotPoses, "RobotPoses", out var robotPoses, out var conversionError) ||
            !TryConvertToMatrix4x4List(coreBoardPoses, "CalibrationBoardPoses", out var boardPoses, out conversionError))
        {
            return OperatorExecutionOutput.Failure(conversionError);
        }

        var calibrationType = HandEyeCalibrationCore.ToRobotCalibrationType(parsedParams.Configuration);
        var openCvMethod = ToOpenCvMethod(parsedParams.Solver);

        RobotHandEyeCalibrationResult result;
        try
        {
            result = await RunCpuBoundWork(
                () => HandEyeCalibrationSolver.SolvePrevalidated(
                    robotPoses,
                    boardPoses,
                    coreRobotPoses,
                    coreBoardPoses,
                    calibrationType,
                    openCvMethod),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "Hand-eye calibration failed.");
            return OperatorExecutionOutput.Failure($"Hand-eye calibration failed: {ex.Message}");
        }

        if (!result.Success)
        {
            return OperatorExecutionOutput.Failure(result.ErrorMessage ?? "Hand-eye calibration failed.");
        }

        var solvedHandEye = HandEyeCalibrationPoseMatrix.FromMatrix4x4(result.HandEyeMatrix);
        var solvedInverse = HandEyeCalibrationPoseMatrix.FromMatrix4x4(result.InverseHandEyeMatrix);
        if (!HandEyeCalibrationCore.TryValidateRigidPose(in solvedHandEye, out var outputVerifyError) ||
            !HandEyeCalibrationCore.TryValidateRigidPose(in solvedInverse, out outputVerifyError))
        {
            return OperatorExecutionOutput.Failure(
                $"[{HandEyeCalibrationCore.InvalidSolverOutputErrorCode}] Solved hand-eye transform failed SE(3) verification: {outputVerifyError}");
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
            parsedParams.CalibrationAssetId,
            calibrationData);

        return OperatorExecutionOutput.Success(output);
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        try
        {
            return HandEyeCalibrationCore.ValidateParameters(@operator);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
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
        robotPoses = [];
        boardPoses = [];

        if (!HandEyeCalibrationCore.TryResolvePoseInputs(inputs, out var coreRobotPoses, out var coreBoardPoses, out error))
        {
            return false;
        }

        if (!TryConvertToMatrix4x4List(coreRobotPoses, "RobotPoses", out robotPoses, out error) ||
            !TryConvertToMatrix4x4List(coreBoardPoses, "CalibrationBoardPoses", out boardPoses, out error))
        {
            robotPoses = [];
            boardPoses = [];
            return false;
        }

        return true;
    }

    internal static RobotHandEyeCalibrationType ParseCalibrationType(Operator @operator)
    {
        if (!HandEyeCalibrationCore.TryReadCalibrationTypeParameter(@operator, out var configuration, out var error))
        {
            throw new InvalidOperationException(error);
        }

        return HandEyeCalibrationCore.ToRobotCalibrationType(configuration);
    }

    internal static HandEyeCalibrationMethod ParseMethod(Operator @operator)
    {
        if (!HandEyeCalibrationCore.TryReadMethodParameter(@operator, out var solver, out _, out var error))
        {
            throw new InvalidOperationException(error);
        }

        return ToOpenCvMethod(solver);
    }

    internal static RobotHandEyeCalibrationType GetCalibrationType(string raw)
    {
        if (!HandEyeCalibrationCore.TryParseCalibrationTypeString(raw, out var configuration, out var error))
        {
            throw new InvalidOperationException(error);
        }

        return HandEyeCalibrationCore.ToRobotCalibrationType(configuration);
    }

    private static HandEyeCalibrationMethod ToOpenCvMethod(HandEyeCalibrationSolverKind solver) => solver switch
    {
        HandEyeCalibrationSolverKind.Tsai => HandEyeCalibrationMethod.TSAI,
        HandEyeCalibrationSolverKind.Park => HandEyeCalibrationMethod.PARK,
        HandEyeCalibrationSolverKind.Horaud => HandEyeCalibrationMethod.HORAUD,
        HandEyeCalibrationSolverKind.Andreff => HandEyeCalibrationMethod.ANDREFF,
        HandEyeCalibrationSolverKind.Daniilidis => HandEyeCalibrationMethod.DANIILIDIS,
        _ => throw new InvalidOperationException("Method must be TSAI, PARK, HORAUD, ANDREFF or DANIILIDIS.")
    };

    private static bool TryConvertToMatrix4x4List(
        IReadOnlyList<HandEyeCalibrationPoseMatrix> source,
        string name,
        out List<Matrix4x4> target,
        out string error)
    {
        target = new List<Matrix4x4>(source.Count);
        error = string.Empty;

        for (var i = 0; i < source.Count; i++)
        {
            if (!source[i].TryToMatrix4x4(out var m))
            {
                target = [];
                error = $"[{HandEyeCalibrationCore.NonFinitePoseErrorCode}] {name}[{i}] overflows single-precision Matrix4x4 range.";
                return false;
            }

            target.Add(m);
        }

        return true;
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
}
