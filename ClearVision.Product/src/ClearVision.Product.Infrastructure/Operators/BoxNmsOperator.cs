// BoxNmsOperator.cs
// 非极大值抑制算子
// 基于纯托管双精度 BoxNmsCore 对候选检测框执行类别分组或跨类别贪心 IoU 去重，并在可选底图上安全裁剪绘制保留框与被抑制框
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Non-maximum suppression for detection boxes.
/// </summary>
[OperatorMeta(
    DisplayName = "候选框抑制",
    Description = "对检测框执行非极大值抑制。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "nms",
    Keywords = new[] { "nms", "box", "iou", "suppression" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(BoxNmsImageContractProvider))]
[OperatorGenerationDependency(typeof(BoxNmsCore))]
[OperatorGenerationDependency(typeof(BoxNmsImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "双精度贪心非极大值抑制与安全视口可视化（Double-Precision Greedy NMS）",
    CoreApi = "BoxNmsCore（TryParseParameters / TryExecute / ComputeIoU / BuildOverlayPlan）+ OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas + OpenCvSharp 安全线段标注",
    ImplementationStrategy = "严格按 CultureInfo.InvariantCulture 与有限值门禁校验参数与多格式检测列表（拒绝 null 项、NaN/±Infinity 及负宽高，零面积退化框前置隔离并计入 Diagnostics）；全程在 IEEE-754 double 域采用局部偏移一维交集与防溢出并集计算 IoU，按类别（Trim + OrdinalIgnoreCase）或跨类别（ClassAgnostic）依八级全序确定性规则执行贪心抑制（IoU > IouThreshold）与 MaxDetections 截断；可选 SourceImage/Image 经统一 28 变体契约准入转为 CV_8UC3 画布，并在 [-16384, 16384] 视口裁剪后以四边线段安全绘制。",
    TimeComplexity = "O(M log M + M^2)，M 为通过零面积隔离与 ScoreThreshold 后的有效候选框数",
    TypicalLatency = "纯数据 < 0.3 ms；含 1080p 图像画布转换与裁剪标注约 1~4 ms",
    SpaceComplexity = "O(N)，含图像输出时额外生成一帧 CV_8UC3 可视化画布",
    SuitableUseCases = new[]
    {
        "深度学习目标检测或多尺度滑动窗口输出重叠候选框的双精度后处理去重（支持同类别分组或跨类别统一抑制）。",
        "大视场拼接超大坐标检测框去重，以及在 CV_8U/CV_16U/CV_32F（1/3/4 通道）洁净原图上安全对比绘制保留框与被抑制框的调试审计场景。"
    },
    UnsuitableUseCases = new[]
    {
        "旋转边界框（OBB）或任意多边形实例分割掩码的几何交并比抑制。"
    },
    KnownLimitations = new[]
    {
        "低于 ScoreThreshold 的框与零面积退化框（Width == 0 或 Height == 0）在预筛选阶段隔离，不计入 SuppressedDetections 与 SuppressedCount，但完整记录于 Diagnostics 诊断计数中。",
        "超出 MaxDetections 上限被截断的高分保留框会归入 SuppressedDetections 列表并计入 SuppressedCount 与 MaxDetectionsTrimmedCount。"
    },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[InputPort("Detections", "检测结果", PortDataType.DetectionList, IsRequired = true, Description = "待执行非极大值抑制的检测框集合，支持 DetectionList、DetectionResult 序列、字典列表或 JSON 检测数组。")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选备用可视化底图（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道图像）；当未提供 SourceImage 时在此图像转换后的 CV_8UC3 画布上绘制保留框与被抑制框。")]
[InputPort("SourceImage", "原始图像", PortDataType.Image, IsRequired = false, Description = "优先使用的洁净原始底图（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道图像），避免在上游已绘制过标注的图像上重复叠画。")]
[OutputPort("Detections", "保留检测框", PortDataType.DetectionList, Description = "经 IoU 抑制与最大数量截断后最终保留的检测框列表。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了保留框（绿色 K）及可选被抑制框（红色 S）的 CV_8UC3 可视化图像；无输入图时不生成该输出。")]
[OutputPort("Count", "保留数量", PortDataType.Integer, Description = "最终保留输出的检测框数量。")]
[OutputPort("InputCount", "输入数量", PortDataType.Integer, Description = "进入算子时的原始输入检测框总数量（含零面积退化框与低于分数阈值的框）。")]
[OutputPort("SuppressedCount", "抑制数量", PortDataType.Integer, Description = "因 IoU 严格大于阈值或超出 MaxDetections 截断而被抑制的候选框总数。")]
[OutputPort("SuppressedDetections", "被抑制检测框", PortDataType.DetectionList, Description = "被 IoU 抑制或超出最大数量截断的检测框集合（不含低于 ScoreThreshold 的预筛框与零面积退化框）。")]
[OutputPort("Diagnostics", "Diagnostics", PortDataType.Any, Description = "包含输入数、退化隔离数、低分过滤数、候选数、保留数、IoU 抑制数、截断抑制数及生效阈值快照的诊断字典。")]
[OperatorParam("IouThreshold", "IoU Threshold", "double", DefaultValue = BoxNmsCore.DefaultIouThreshold, Min = BoxNmsCore.MinIouThreshold, Max = BoxNmsCore.MaxIouThreshold, Description = "交并比（IoU）抑制阈值（0.1~1.0）；低分框与已保留框的双精度 IoU 严格大于该值时被抑制。")]
[OperatorParam("ScoreThreshold", "Score Threshold", "double", DefaultValue = BoxNmsCore.DefaultScoreThreshold, Min = BoxNmsCore.MinScoreThreshold, Max = BoxNmsCore.MaxScoreThreshold, Description = "预筛选最低置信度阈值（0.0~1.0），低于此分数的候选框在执行 NMS 前直接剔除。")]
[OperatorParam("MaxDetections", "Max Detections", "int", DefaultValue = BoxNmsCore.DefaultMaxDetections, Min = BoxNmsCore.MinMaxDetections, Max = BoxNmsCore.MaxMaxDetections, Description = "允许保留的最大检测框总数（1~1000），超出部分按确定性置信度次序截断并归入被抑制列表。")]
[OperatorParam("ShowSuppressed", "Show Suppressed", "bool", DefaultValue = BoxNmsCore.DefaultShowSuppressed, Description = "在输出可视化图像时是否同时以红色细框绘制被抑制的候选框（标记前缀 S）。")]
[OperatorParam("ClassAgnostic", "跨类别抑制", "bool", DefaultValue = BoxNmsCore.DefaultClassAgnostic, Description = "是否忽略类别标签跨所有类别统一执行贪心 IoU 抑制；默认 false（仅在归一化相同 Label 组内抑制）。")]
[OperatorParameterRule(
    "ShowSuppressed",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    ReasonCode = BoxNmsCore.ShowSuppressedRuleReasonCode)]
[OperatorParameterRule(
    "ClassAgnostic",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    ReasonCode = BoxNmsCore.ClassAgnosticRuleReasonCode)]
public class BoxNmsOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.BoxNms;

    public BoxNmsOperator(ILogger<BoxNmsOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryValidateAndResolveOptionalCanvasSource(@operator, inputs, out var selectedSourceMat, out var imageError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageError));
        }

        if (!BoxNmsCore.TryExecute(@operator, inputs, out var executionResult, out var nmsError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(nmsError));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var outputPayload = new Dictionary<string, object>
        {
            { "Detections", executionResult.KeptDetections },
            { "Count", executionResult.KeptDetections.Count },
            { "InputCount", executionResult.Outcome.InputCount },
            { "SuppressedCount", executionResult.SuppressedDetections.Count },
            { "SuppressedDetections", executionResult.SuppressedDetections },
            { "Diagnostics", executionResult.Diagnostics }
        };

        if (selectedSourceMat is not null)
        {
            Mat? canvas = null;
            try
            {
                canvas = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(selectedSourceMat);
                var overlayPlan = BoxNmsCore.BuildOverlayPlan(
                    canvas.Cols,
                    canvas.Rows,
                    executionResult.Outcome,
                    executionResult.Parameters.ShowSuppressed);

                DrawClippedBoxes(canvas, overlayPlan.SuppressedBoxes, new Scalar(0, 0, 255), thickness: 1);
                DrawClippedBoxes(canvas, overlayPlan.KeptBoxes, new Scalar(0, 255, 0), thickness: 2);

                var outputMat = canvas;
                canvas = null;
                var imageOutput = CreateImageOutput(outputMat, outputPayload);
                return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.LogWarning(ex, "BoxNms visualization rendering failed.");
                return Task.FromResult(OperatorExecutionOutput.Failure($"BoxNms visualization rendering failed: {ex.Message}"));
            }
            finally
            {
                canvas?.Dispose();
            }
        }

        return Task.FromResult(OperatorExecutionOutput.Success(outputPayload));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        BoxNmsCore.ValidateParameters(@operator);

    private bool TryValidateAndResolveOptionalCanvasSource(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out Mat? selectedSourceMat,
        out string error)
    {
        selectedSourceMat = null;
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        if (!BoxNmsCore.TryGetOptionalInputEntry(
                inputs,
                "SourceImage",
                out var hasSourceImage,
                out var sourceImageKey,
                out var rawSourceImage,
                out error) ||
            !BoxNmsCore.TryGetOptionalInputEntry(
                inputs,
                "Image",
                out var hasImage,
                out var imageKey,
                out var rawImage,
                out error))
        {
            return false;
        }

        var hasNonNullSourceImage = hasSourceImage && rawSourceImage is not null;
        var hasNonNullImage = hasImage && rawImage is not null;
        if (!hasNonNullSourceImage && !hasNonNullImage)
        {
            return true;
        }

        if (hasNonNullSourceImage && !string.Equals(sourceImageKey, "SourceImage", StringComparison.Ordinal))
        {
            inputs.Remove(sourceImageKey);
            inputs["SourceImage"] = rawSourceImage!;
        }

        if (hasNonNullImage && !string.Equals(imageKey, "Image", StringComparison.Ordinal))
        {
            inputs.Remove(imageKey);
            inputs["Image"] = rawImage!;
        }

        ImageWrapper? sourceWrapper = null;
        if (hasNonNullSourceImage)
        {
            if (!TryGetInputImage(inputs, "SourceImage", out sourceWrapper) || sourceWrapper is null)
            {
                error = "Input 'SourceImage' is not a valid image.";
                return false;
            }

            var candidate = sourceWrapper.GetMat();
            if (candidate.Empty() || candidate.Rows <= 0 || candidate.Cols <= 0)
            {
                error = "Input 'SourceImage' image cannot be empty.";
                return false;
            }
        }

        ImageWrapper? fallbackWrapper = null;
        if (hasNonNullImage)
        {
            if (!TryGetInputImage(inputs, "Image", out fallbackWrapper) || fallbackWrapper is null)
            {
                error = "Input 'Image' is not a valid image.";
                return false;
            }

            var candidate = fallbackWrapper.GetMat();
            if (candidate.Empty() || candidate.Rows <= 0 || candidate.Cols <= 0)
            {
                error = "Input 'Image' image cannot be empty.";
                return false;
            }
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var contractError))
        {
            error = contractError;
            return false;
        }

        Mat? sourceMat = null;
        if (sourceWrapper is not null &&
            !TryVerifyAdmittedMat(sourceWrapper.GetMat(), "SourceImage", out sourceMat, out error))
        {
            return false;
        }

        Mat? fallbackMat = null;
        if (fallbackWrapper is not null &&
            !TryVerifyAdmittedMat(fallbackWrapper.GetMat(), "Image", out fallbackMat, out error))
        {
            return false;
        }

        selectedSourceMat = sourceMat ?? fallbackMat;
        return true;
    }

    private static bool TryVerifyAdmittedMat(
        Mat candidateMat,
        string canonicalPortName,
        out Mat? verifiedMat,
        out string error)
    {
        verifiedMat = null;
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(candidateMat.Depth());
        if (!BoxNmsCore.IsSupportedImageLayout(depthName, candidateMat.Channels(), out _, out error))
        {
            return false;
        }

        if (depthName == BoxNmsCore.DepthCv32F && !Cv2.CheckRange(candidateMat, quiet: true))
        {
            error = $"{BoxNmsCore.FailureCodeNonFiniteInput}: Input '{canonicalPortName}' CV_32F image contains NaN or Infinity values.";
            return false;
        }

        verifiedMat = candidateMat;
        error = string.Empty;
        return true;
    }

    private static void DrawClippedBoxes(
        Mat canvas,
        IReadOnlyList<BoxNmsClippedBox> boxes,
        Scalar color,
        int thickness)
    {
        for (var i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            for (var s = 0; s < box.Segments.Count; s++)
            {
                var seg = box.Segments[s];
                Cv2.Line(
                    canvas,
                    new Point(seg.X1, seg.Y1),
                    new Point(seg.X2, seg.Y2),
                    color,
                    thickness,
                    LineTypes.Link8);
            }

            Cv2.PutText(
                canvas,
                box.LabelText,
                new Point(box.LabelX, box.LabelY),
                HersheyFonts.HersheySimplex,
                0.4,
                color,
                1,
                LineTypes.Link8);
        }
    }
}
