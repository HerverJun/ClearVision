using System.Numerics;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "手眼标定验证",
    Description = "验证手眼标定 CalibrationBundleV2 并生成质量指标、HTML 报告和位姿建议。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "hand-eye-validation",
    Keywords = new[] { "handeye", "validation", "calibration report" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "手眼标定三维位姿一致性验证",
    CoreApi = "CalibrationBundleV2Json.TryDeserialize -> HandEyeCalibrationValidator.Validate",
    ImplementationStrategy = "解析独立验证集的机器人位姿、标定板位姿与 HandEye 类型 CalibrationBundleV2 标定包，基于静态参考系闭环约束评估眼在手上或眼在手外构型下的平移与旋转一致性，输出标量误差、质量评级、HTML 报告、改进建议及更新质量元数据后的标定包。",
    TimeComplexity = "O(N)（N 为验证位姿对数量）",
    TypicalLatency = "HandEyeCalibrationValidatorContractRunner 契约基线：24 组用例通过，合成位姿包平均耗时约 1.8 ms",
    SpaceComplexity = "O(N)（存储 N 组验证位姿矩阵与一致性报告数据）",
    SuitableUseCases = new[]
    {
        "使用独立采集的机器人与标定板位姿样本，对手眼标定结果进行离线复核或现场调试一致性检验。",
        "在下游坐标转换算子消费 CalibrationBundleV2 之前执行自动化质量门禁拦截。",
        "生成面向现场工程师的可视化 HTML 精度诊断报告与补充验证位姿建议。"
    },
    UnsuitableUseCases = new[]
    {
        "从零求解手眼变换矩阵本身（AX=XB 求解请使用 HandEyeCalibration 算子）。",
        "直接输入未按平台标准位姿 Schema 归一化的任意畸形位姿数组。",
        "将 HTML 报告文本作为下游自动化解析契约（自动化逻辑应消费标量误差与 Quality 端口）。"
    },
    KnownLimitations = new[]
    {
        "缺失 RobotPoses 或 CalibrationBoardPoses 会触发执行失败，调用方不应硬编码绑定具体错误文本。",
        "位姿 JSON 必须遵循 Pose3DSerialization 使用的平台 Matrix4x4 行主序序列化格式。",
        "质量阈值是基于验证样本闭环一致性的工程门禁，不等同于完整的产线计量不确定度模型。"
    },
    Dependencies = new[] { "System.Numerics" }
)]
[InputPort("RobotPoses", "机器人位姿列表", PortDataType.Any, IsRequired = true, Description = "用于精度验证的机器人 4x4 齐次位姿序列，必须与标定板位姿按采样顺序一一对应。")]
[InputPort("CalibrationBoardPoses", "标定板位姿列表", PortDataType.Any, IsRequired = true, Description = "用于精度验证的相机系标定板 4x4 齐次外参位姿序列，数量须与机器人位姿一致。")]
[InputPort("CalibrationData", "标定数据", PortDataType.String, IsRequired = false, Description = "待验证的 HandEye 类型 CalibrationBundleV2 JSON 字符串（必须包含有效的 Transform3D 刚体矩阵）。")]
[OutputPort("CalibrationData", "标定数据", PortDataType.String, Description = "写入最新验证误差、质量等级与 Accepted 门禁状态后的 HandEye 类型 CalibrationBundleV2 JSON 字符串。")]
[OutputPort("MeanError", "平均误差", PortDataType.Float, Description = "验证位姿集上的闭环平均三维平移误差（单位与标定包 Unit 一致，通常为 m）。")]
[OutputPort("MaxError", "最大误差", PortDataType.Float, Description = "验证位姿集上的闭环最大单点三维平移误差（单位与标定包 Unit 一致，通常为 m）。")]
[OutputPort("MeanRotationError", "平均旋转误差", PortDataType.Float, Description = "验证位姿集上的闭环平均姿态旋转角度残差（单位：度 deg）。")]
[OutputPort("Quality", "质量评级", PortDataType.String, Description = "手眼一致性验证质量评级（如 excellent、good、acceptable、poor），poor 表示未通过验收。")]
[OutputPort("HtmlReport", "HTML诊断报告", PortDataType.String, Description = "包含逐位姿残差明细与统计评估的可视化 HTML 验证报告文本。")]
[OutputPort("Suggestions", "优化建议", PortDataType.Any, Description = "根据验证误差分布生成的标定重采或工装排查建议列表。")]
[OutputPort("SuggestedValidationPoses", "建议验证位姿", PortDataType.String, Description = "推荐补充测试的机器人验证位姿 JSON 字符串。")]
[OperatorParam("CalibrationType", "Calibration Type", "enum", DefaultValue = "eye_in_hand", Options = new[] { "eye_in_hand|眼在手上", "eye_to_hand|眼在手外" }, Description = "待验证的手眼系统构型：eye_in_hand 为相机随机械臂末端运动，eye_to_hand 为相机固定安装于基座外部。")]
public sealed class HandEyeCalibrationValidatorOperator : OperatorBase
{
    public HandEyeCalibrationValidatorOperator(ILogger<HandEyeCalibrationValidatorOperator> logger)
        : base(logger)
    {
    }

    public override OperatorType OperatorType => OperatorType.HandEyeCalibrationValidator;

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!HandEyeCalibrationOperator.TryResolveInputs(inputs, out var robotPoses, out var boardPoses, out var inputError))
        {
            return OperatorExecutionOutput.Failure(inputError);
        }

        if (!TryResolveHandEyeMatrix(inputs, out var handEyeMatrix, out var sourceBundle, out var matrixError))
        {
            return OperatorExecutionOutput.Failure(matrixError);
        }

        var calibrationType = HandEyeCalibrationOperator.ParseCalibrationType(@operator);
        try
        {
            var report = await RunCpuBoundWork(
                () => HandEyeCalibrationValidator.Validate(robotPoses, boardPoses, handEyeMatrix, calibrationType),
                cancellationToken);

            var outputBundle = BuildOutputBundle(sourceBundle, handEyeMatrix, report, calibrationType, robotPoses.Count);
            var calibrationData = CalibrationBundleV2Json.Serialize(outputBundle);

            return OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["CalibrationData"] = calibrationData,
                ["MeanError"] = report.MeanError,
                ["MaxError"] = report.MaxError,
                ["MeanRotationError"] = report.MeanRotationErrorDegrees,
                ["Quality"] = report.Quality,
                ["HtmlReport"] = report.HtmlReport,
                ["Suggestions"] = report.Suggestions,
                ["SuggestedValidationPoses"] = report.SuggestedValidationPosesJson
            });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Hand-eye validation failed.");
            return OperatorExecutionOutput.Failure($"Hand-eye validation failed: {ex.Message}");
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        try
        {
            _ = HandEyeCalibrationOperator.ParseCalibrationType(@operator);
            return ValidationResult.Valid();
        }
        catch (Exception ex)
        {
            return ValidationResult.Invalid(ex.Message);
        }
    }

    private static bool TryResolveHandEyeMatrix(
        Dictionary<string, object>? inputs,
        out Matrix4x4 matrix,
        out CalibrationBundleV2? sourceBundle,
        out string error)
    {
        matrix = Matrix4x4.Identity;
        sourceBundle = null;
        error = "CalibrationData is required.";

        if (inputs == null)
        {
            return false;
        }

        if (inputs.TryGetValue("CalibrationData", out var calibrationObj) &&
            calibrationObj is string calibrationData &&
            !string.IsNullOrWhiteSpace(calibrationData))
        {
            if (!CalibrationBundleV2Json.TryDeserialize(calibrationData, out var bundle, out var deserializeError))
            {
                error = $"Invalid CalibrationData: {deserializeError}";
                return false;
            }

            if (bundle.CalibrationKind != CalibrationKindV2.HandEye)
            {
                error = $"CalibrationData is not HandEye kind: {bundle.CalibrationKind}.";
                return false;
            }

            if (!CalibrationBundleV2Json.TryRequireTransform3D(bundle, out var transform3D, out var requireError))
            {
                error = requireError;
                return false;
            }

            if (!CalibrationBundleV2PoseHelpers.TryToMatrix4x4(transform3D.Matrix, out matrix, out var matrixError))
            {
                error = matrixError;
                return false;
            }

            sourceBundle = bundle;
            error = string.Empty;
            return true;
        }

        return false;
    }

    private static CalibrationBundleV2 BuildOutputBundle(
        CalibrationBundleV2? sourceBundle,
        Matrix4x4 handEyeMatrix,
        HandEyeValidationReport report,
        RobotHandEyeCalibrationType calibrationType,
        int sampleCount)
    {
        var accepted = !string.Equals(report.Quality, "poor", StringComparison.OrdinalIgnoreCase);
        var diagnostics = new List<string>
        {
            $"quality={report.Quality}",
            $"validated_at={DateTime.UtcNow:O}"
        };
        diagnostics.AddRange(report.Suggestions.Take(3));

        var inverseMatrix = Matrix4x4.Invert(handEyeMatrix, out var inv)
            ? CalibrationBundleV2PoseHelpers.ToJaggedMatrix4x4(inv)
            : null;

        return new CalibrationBundleV2
        {
            CalibrationKind = CalibrationKindV2.HandEye,
            TransformModel = TransformModelV2.Rigid3D,
            SourceFrame = sourceBundle?.SourceFrame ?? "camera",
            TargetFrame = sourceBundle?.TargetFrame ?? (calibrationType == RobotHandEyeCalibrationType.EyeInHand ? "tool" : "base"),
            Unit = sourceBundle?.Unit ?? "m",
            Transform3D = new CalibrationTransform3DV2
            {
                Model = TransformModelV2.Rigid3D,
                Matrix = CalibrationBundleV2PoseHelpers.ToJaggedMatrix4x4(handEyeMatrix),
                InverseMatrix = inverseMatrix
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = accepted,
                MeanError = report.MeanError,
                MaxError = report.MaxError,
                InlierCount = sampleCount,
                TotalSampleCount = sampleCount,
                Diagnostics = diagnostics
            },
            ProducerOperator = nameof(HandEyeCalibrationValidatorOperator)
        };
    }
}
