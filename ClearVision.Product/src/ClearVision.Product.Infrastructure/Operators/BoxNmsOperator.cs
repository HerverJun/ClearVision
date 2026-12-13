// BoxNmsOperator.cs
// 非极大值抑制算子
// 对候选框执行 NMS 去重并保留最优结果
// 作者：蘅芜君
using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using DetectionListValue = ClearVision.Product.Core.ValueObjects.DetectionList;
using DetectionResultValue = ClearVision.Product.Core.ValueObjects.DetectionResult;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Non-maximum suppression for detection boxes.
/// </summary>
[OperatorMeta(
    DisplayName = "候选框抑制",
    Description = "对检测框执行非极大值抑制。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "nms",
    Keywords = new[] { "nms", "box", "iou", "suppression" }
)]
[AlgorithmInfo(
    Name = "按类别分组贪心非极大值抑制（Class-wise Greedy NMS）",
    CoreApi = "按类别分组置信度排序 + 轴对齐矩形 IoU 计算 + OpenCvSharp.Cv2.Rectangle",
    ImplementationStrategy = "先过滤低于 ScoreThreshold 的候选框，按 Label（忽略大小写）分组后依置信度降序、面积降序执行贪心 IoU 抑制，再按 MaxDetections 截断全局保留总数并生成统计诊断字典与可选标注图像。",
    TimeComplexity = "O(N^2)，N 为通过分数阈值后的候选框数量",
    TypicalLatency = "纯数据 < 0.5 ms；含图像标注约 1~4 ms",
    SpaceComplexity = "O(N)，含图像输出时额外克隆一帧图像内存",
    SuitableUseCases = new[] { "多尺度滑动窗口或深度学习检测模型输出重叠框的后处理去重。", "需要同时审计保留框与被抑制框并对比绘制在洁净原图上的调试场景。" },
    UnsuitableUseCases = new[] { "跨不同类别之间的互斥抑制（本算子仅在相同 Label 组内计算 IoU 抑制）。", "旋转边界框（OBB）或多边形掩码的重叠抑制。" },
    KnownLimitations = new[] { "低于 ScoreThreshold 的框在预过滤阶段直接丢弃，不会计入 SuppressedDetections 与 SuppressedCount。", "超出 MaxDetections 上限被截断的高分框会被追加入 SuppressedDetections 列表。" },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[InputPort("Detections", "检测结果", PortDataType.DetectionList, IsRequired = true, Description = "待执行非极大值抑制的检测框集合，支持 DetectionList、DetectionResult 序列或字典列表。")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选备用可视化底图；当未提供 SourceImage 时在此图像克隆上绘制保留框与被抑制框。")]
[InputPort("SourceImage", "原始图像", PortDataType.Image, IsRequired = false, Description = "优先使用的洁净原始底图，避免在上游已绘制过标注的图像上重复叠画。")]
[OutputPort("Detections", "保留检测框", PortDataType.DetectionList, Description = "经类别内 IoU 抑制与最大数量截断后最终保留的检测框列表。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了保留框（绿色 K）及可选被抑制框（红色 S）的可视化图像；无输入图时不生成该输出。")]
[OutputPort("Count", "保留数量", PortDataType.Integer, Description = "最终保留输出的检测框数量。")]
[OutputPort("InputCount", "输入数量", PortDataType.Integer, Description = "进入算子时的原始输入检测框总数量（含低于分数阈值的框）。")]
[OutputPort("SuppressedCount", "抑制数量", PortDataType.Integer, Description = "因 IoU 超出阈值或超出 MaxDetections 截断而被抑制的候选框总数。")]
[OutputPort("SuppressedDetections", "被抑制检测框", PortDataType.DetectionList, Description = "被 IoU 抑制或超出最大数量截断的检测框集合（不含低于 ScoreThreshold 的预筛框）。")]
[OutputPort("Diagnostics", "Diagnostics", PortDataType.Any, Description = "包含输入数、过筛候选数、保留数、抑制数及生效阈值快照的诊断字典。")]
[OperatorParam("IouThreshold", "IoU Threshold", "double", DefaultValue = 0.45, Min = 0.1, Max = 1.0, Description = "交并比（IoU）抑制阈值（0.1~1.0）；同类别低分框与已保留框的 IoU 严格大于该值时被抑制。")]
[OperatorParam("ScoreThreshold", "Score Threshold", "double", DefaultValue = 0.25, Min = 0.0, Max = 1.0, Description = "预筛选最低置信度阈值（0.0~1.0），低于此分数的候选框在执行 NMS 前直接剔除。")]
[OperatorParam("MaxDetections", "Max Detections", "int", DefaultValue = 100, Min = 1, Max = 1000, Description = "跨所有类别允许保留的最大检测框总数（1~1000），超出部分按置信度排序截断并归入抑制列表。")]
[OperatorParam("ShowSuppressed", "Show Suppressed", "bool", DefaultValue = true, Description = "在输出可视化图像时是否同时以红色细框绘制被抑制的候选框（标记前缀 S）。")]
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
        if (inputs == null || !inputs.TryGetValue("Detections", out var detObj) || !TryParseDetectionList(detObj, out var detections))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Detections' is required"));
        }

        var iouThreshold = GetDoubleParam(@operator, "IouThreshold", 0.45, 0.1, 1.0);
        var scoreThreshold = GetDoubleParam(@operator, "ScoreThreshold", 0.25, 0.0, 1.0);
        var maxDetections = GetIntParam(@operator, "MaxDetections", 100, 1, 1000);
        var showSuppressed = GetBoolParam(@operator, "ShowSuppressed", true);
        var inputCount = detections.Count;

        var candidates = OrderDetections(detections.Where(d => d.Confidence >= scoreThreshold)).ToList();

        var kept = new List<DetectionResultValue>();
        var suppressed = new List<DetectionResultValue>();

        foreach (var group in candidates.GroupBy(d => d.Label ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            var groupCandidates = OrderDetections(group).ToList();
            var removed = new bool[groupCandidates.Count];

            for (var i = 0; i < groupCandidates.Count; i++)
            {
                if (removed[i])
                {
                    continue;
                }

                var current = groupCandidates[i];
                kept.Add(current);

                for (var j = i + 1; j < groupCandidates.Count; j++)
                {
                    if (removed[j])
                    {
                        continue;
                    }

                    var iou = IoU(current, groupCandidates[j]);
                    if (iou > iouThreshold)
                    {
                        removed[j] = true;
                        suppressed.Add(groupCandidates[j]);
                    }
                }
            }
        }

        if (kept.Count > maxDetections)
        {
            var orderedKept = OrderDetections(kept).ToList();
            foreach (var truncatedDetection in orderedKept.Skip(maxDetections))
            {
                suppressed.Add(truncatedDetection);
            }

            kept = orderedKept.Take(maxDetections).ToList();
        }

        var outputDetections = new DetectionListValue(kept);
        var suppressedDetections = new DetectionListValue(OrderDetections(suppressed).ToList());
        var diagnostics = CreateDiagnostics(
            inputCount,
            candidates.Count,
            outputDetections,
            suppressedDetections,
            iouThreshold,
            scoreThreshold,
            maxDetections);

        // Try to use SourceImage first (clean image), fallback to Image (may have previous drawings)
        var imageToUse = TryGetInputImage(inputs, "SourceImage", out var sourceImageWrapper) && sourceImageWrapper != null
            ? sourceImageWrapper
            : (TryGetInputImage(inputs, out var imageWrapper) && imageWrapper != null ? imageWrapper : null);

        if (imageToUse != null)
        {
            var src = imageToUse.GetMat();
            if (!src.Empty())
            {
                var resultImage = src.Clone();
                if (showSuppressed)
                {
                    DrawDetections(resultImage, suppressedDetections.Detections, new Scalar(0, 0, 255), 1, "S");
                }

                DrawDetections(resultImage, kept, new Scalar(0, 255, 0), 2, "K");

                var output = CreateImageOutput(resultImage, new Dictionary<string, object>
                {
                    { "Detections", outputDetections },
                    { "Count", outputDetections.Count },
                    { "InputCount", inputCount },
                    { "SuppressedCount", suppressedDetections.Count },
                    { "SuppressedDetections", suppressedDetections },
                    { "Diagnostics", diagnostics }
                });
                return Task.FromResult(OperatorExecutionOutput.Success(output));
            }
        }

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Detections", outputDetections },
            { "Count", outputDetections.Count },
            { "InputCount", inputCount },
            { "SuppressedCount", suppressedDetections.Count },
            { "SuppressedDetections", suppressedDetections },
            { "Diagnostics", diagnostics }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var iouThreshold = GetDoubleParam(@operator, "IouThreshold", 0.45);
        if (iouThreshold < 0.1 || iouThreshold > 1.0)
        {
            return ValidationResult.Invalid("IouThreshold must be in [0.1, 1.0]");
        }

        var scoreThreshold = GetDoubleParam(@operator, "ScoreThreshold", 0.25);
        if (scoreThreshold < 0 || scoreThreshold > 1.0)
        {
            return ValidationResult.Invalid("ScoreThreshold must be in [0, 1.0]");
        }

        return ValidationResult.Valid();
    }

    private static float IoU(DetectionResultValue a, DetectionResultValue b)
    {
        var ax1 = a.X;
        var ay1 = a.Y;
        var ax2 = a.X + a.Width;
        var ay2 = a.Y + a.Height;

        var bx1 = b.X;
        var by1 = b.Y;
        var bx2 = b.X + b.Width;
        var by2 = b.Y + b.Height;

        var xx1 = Math.Max(ax1, bx1);
        var yy1 = Math.Max(ay1, by1);
        var xx2 = Math.Min(ax2, bx2);
        var yy2 = Math.Min(ay2, by2);

        var interW = Math.Max(0, xx2 - xx1);
        var interH = Math.Max(0, yy2 - yy1);
        var inter = interW * interH;

        var areaA = Math.Max(0, a.Width) * Math.Max(0, a.Height);
        var areaB = Math.Max(0, b.Width) * Math.Max(0, b.Height);
        var union = areaA + areaB - inter;
        if (union <= 0)
        {
            return 0;
        }

        return inter / union;
    }

    private static void DrawDetections(Mat image, IEnumerable<DetectionResultValue> detections, Scalar color, int thickness, string tag)
    {
        foreach (var d in detections)
        {
            var rect = new Rect((int)Math.Round(d.X), (int)Math.Round(d.Y), (int)Math.Round(d.Width), (int)Math.Round(d.Height));
            rect = ClampRect(rect, image.Width, image.Height);
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                continue;
            }

            Cv2.Rectangle(image, rect, color, thickness);
            var text = $"{tag}:{d.Label} {d.Confidence:P0}";
            Cv2.PutText(image, text, new Point(rect.X, Math.Max(12, rect.Y - 4)), HersheyFonts.HersheySimplex, 0.4, color, 1);
        }
    }

    private static Rect ClampRect(Rect rect, int width, int height)
    {
        var x = Math.Clamp(rect.X, 0, width - 1);
        var y = Math.Clamp(rect.Y, 0, height - 1);
        var w = Math.Clamp(rect.Width, 0, width - x);
        var h = Math.Clamp(rect.Height, 0, height - y);
        return new Rect(x, y, w, h);
    }

    private static IOrderedEnumerable<DetectionResultValue> OrderDetections(IEnumerable<DetectionResultValue> detections)
    {
        return detections
            .OrderByDescending(d => d.Confidence)
            .ThenByDescending(d => d.Area)
            .ThenBy(d => d.X)
            .ThenBy(d => d.Y)
            .ThenBy(d => d.Label ?? string.Empty, StringComparer.Ordinal);
    }

    private static bool TryParseDetectionList(object? obj, out List<DetectionResultValue> detections)
    {
        detections = new List<DetectionResultValue>();
        if (obj == null)
        {
            return false;
        }

        if (obj is DetectionListValue detectionList)
        {
            detections = detectionList.Detections.ToList();
            return true;
        }

        if (obj is IEnumerable<DetectionResultValue> typedSeq)
        {
            detections = typedSeq.ToList();
            return true;
        }

        if (obj is IEnumerable enumerable)
        {
            var hasAnyItem = false;
            foreach (var item in enumerable)
            {
                hasAnyItem = true;
                if (TryParseDetection(item, out var d))
                {
                    detections.Add(d);
                }
            }

            return !hasAnyItem || detections.Count > 0;
        }

        return false;
    }

    private static bool TryParseDetection(object? obj, out DetectionResultValue detection)
    {
        detection = new DetectionResultValue();
        if (obj == null)
        {
            return false;
        }

        if (obj is DetectionResultValue det)
        {
            detection = det;
            return true;
        }

        if (obj is IDictionary<string, object> dict)
        {
            if (!TryGetFloat(dict, "X", out var x) ||
                !TryGetFloat(dict, "Y", out var y) ||
                !TryGetFloat(dict, "Width", out var w) ||
                !TryGetFloat(dict, "Height", out var h))
            {
                return false;
            }

            TryGetFloat(dict, "Confidence", out var conf);
            var label = TryGetString(dict, "Label", out var lbl) ? lbl : "object";
            detection = new DetectionResultValue(label, conf, x, y, w, h);
            return true;
        }

        if (obj is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(e => e.Key != null)
                .ToDictionary(e => e.Key!.ToString() ?? string.Empty, e => e.Value ?? 0f, StringComparer.OrdinalIgnoreCase);
            return TryParseDetection(normalized, out detection);
        }

        return false;
    }

    private static bool TryGetFloat(IDictionary<string, object> dict, string key, out float value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            float f => (value = f) == f,
            double d => (value = (float)d) == (float)d,
            int i => (value = i) == i,
            long l => (value = l) == l,
            _ => float.TryParse(raw.ToString(), out value)
        };
    }

    private static bool TryGetString(IDictionary<string, object> dict, string key, out string value)
    {
        value = string.Empty;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        value = raw.ToString() ?? string.Empty;
        return true;
    }

    private static Dictionary<string, object> CreateDiagnostics(
        int inputCount,
        int candidateCount,
        DetectionListValue keptDetections,
        DetectionListValue suppressedDetections,
        double iouThreshold,
        double scoreThreshold,
        int maxDetections)
    {
        return new Dictionary<string, object>
        {
            ["InputCount"] = inputCount,
            ["CandidateCount"] = candidateCount,
            ["KeptCount"] = keptDetections.Count,
            ["SuppressedCount"] = suppressedDetections.Count,
            ["IouThreshold"] = iouThreshold,
            ["ScoreThreshold"] = scoreThreshold,
            ["MaxDetections"] = maxDetections,
            ["KeptDetections"] = keptDetections,
            ["SuppressedDetections"] = suppressedDetections
        };
    }
}


