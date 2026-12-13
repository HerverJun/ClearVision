// BoundingBoxFilterOperator.cs
// 边界框过滤算子
// 按面积、类别、置信度等条件过滤检测框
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
/// Filters detection boxes by area/class/region/score.
/// </summary>
[OperatorMeta(
    DisplayName = "候选框筛选",
    Description = "按面积、类别、区域或分数过滤检测结果。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "filter",
    Keywords = new[] { "bounding box filter", "detection filter", "class filter", "area filter", "score" }
)]
[AlgorithmInfo(
    Name = "检测边界框多维条件过滤与叠加可视化",
    CoreApi = "LINQ 条件谓词过滤 + OpenCvSharp.Cv2.Rectangle / Cv2.PutText",
    ImplementationStrategy = "将上游检测列表归一化解析为 DetectionResult 集合，按面积区间、类别集合、中心点矩形落入或置信度阈值执行主过滤并叠加 MinScore 后置门限；当提供输入图像时克隆画布绘制输入框、ROI 区域与保留框。",
    TimeComplexity = "O(N) 过滤；启用图像可视化去重时最坏 O(N^2)",
    TypicalLatency = "纯数据 < 0.3 ms；含图像绘制约 1~4 ms",
    SpaceComplexity = "O(N)，含图像输出时额外克隆一帧图像内存",
    SuitableUseCases = new[] { "在目标检测后剔除面积过大过小的噪点框或非关注类别。", "限定矩形有效检测区域（按框中心点落入判定）并过滤低置信度候选框。" },
    UnsuitableUseCases = new[] { "消除同类别高重叠冗余框（应使用候选框抑制 BoxNms 算子）。", "任意多边形或旋转矩形区域的精确几何裁剪。" },
    KnownLimitations = new[] { "Region 模式在 RegionW<=0 或 RegionH<=0 时将视作无效空区域并过滤掉所有候选框。", "可视化图层内部会对置信度 >= max(MinScore, 0.25) 的框做 IoU>0.45 简化抽稀显示，不影响 Detections 实际数据输出。" },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[InputPort("Detections", "检测结果", PortDataType.DetectionList, IsRequired = true, Description = "待筛选的候选框列表，支持 DetectionList、DetectionResult 序列或含 X/Y/Width/Height 键的字典集合。")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选底图；提供非空图像时将在克隆图上叠加绘制输入框（IN）、区域框与保留框（KEEP）。")]
[OutputPort("Detections", "筛选结果", PortDataType.DetectionList, Description = "满足当前过滤模式及最低分数门限的保留检测框列表（DetectionList）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加了筛选前后候选框与区域边框的可视化图像；未提供输入图像时不包含该输出键。")]
[OutputPort("Count", "保留数量", PortDataType.Integer, Description = "通过筛选条件保留下来的检测框总数量。")]
[OperatorParam("FilterMode", "Filter Mode", "enum", DefaultValue = "Area", Options = new[] { "Area|按面积", "Class|按类别", "Region|按区域", "Score|按分数" }, Description = "主筛选维度：按框像素面积区间、目标类别白名单、中心点所在矩形区域或置信度分数过滤。")]
[OperatorParam("MinArea", "Min Area", "int", DefaultValue = 0, Min = 0, Description = "Area 模式下的最小包围盒面积阈值（平方像素，含边界），需小于等于 MaxArea。")]
[OperatorParam("MaxArea", "Max Area", "int", DefaultValue = 9999999, Min = 0, Description = "Area 模式下的最大包围盒面积阈值（平方像素，含边界），需大于等于 MinArea。")]
[OperatorParam("TargetClasses", "Target Classes", "string", DefaultValue = "", Description = "Class 模式下允许保留的目标类别名称列表，多个类别以英文逗号分隔（忽略大小写）；留空则保留全部类别。")]
[OperatorParam("MinScore", "Min Score", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "最低置信度阈值（0.0~1.0）；在 Score 模式作为主条件，在其他模式下大于 0 时也会作为后置附加过滤条件生效。")]
[OperatorParam("RegionX", "Region X", "int", DefaultValue = 0, Description = "Region 模式下有效筛选矩形左上角 X 坐标（像素），仅保留中心点落入该矩形的候选框。")]
[OperatorParam("RegionY", "Region Y", "int", DefaultValue = 0, Description = "Region 模式下有效筛选矩形左上角 Y 坐标（像素），仅保留中心点落入该矩形的候选框。")]
[OperatorParam("RegionW", "Region Width", "int", DefaultValue = 0, Description = "Region 模式下有效筛选矩形宽度（像素，右边界开区间）；小于等于 0 时输出空结果。")]
[OperatorParam("RegionH", "Region Height", "int", DefaultValue = 0, Description = "Region 模式下有效筛选矩形高度（像素，下边界开区间）；小于等于 0 时输出空结果。")]
public class BoundingBoxFilterOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.BoxFilter;

    public BoundingBoxFilterOperator(ILogger<BoundingBoxFilterOperator> logger) : base(logger)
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

        var mode = GetStringParam(@operator, "FilterMode", "Area");
        var minArea = GetDoubleParam(@operator, "MinArea", 0, 0);
        var maxArea = GetDoubleParam(@operator, "MaxArea", 9999999, 0);
        var minScore = GetDoubleParam(@operator, "MinScore", 0.0, 0.0, 1.0);
        var targetClassesRaw = GetStringParam(@operator, "TargetClasses", "");
        var targetClasses = targetClassesRaw
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rx = GetIntParam(@operator, "RegionX", 0);
        var ry = GetIntParam(@operator, "RegionY", 0);
        var rw = GetIntParam(@operator, "RegionW", 0);
        var rh = GetIntParam(@operator, "RegionH", 0);
        var region = new Rect(rx, ry, Math.Max(0, rw), Math.Max(0, rh));
        var normalizedMode = mode.Trim().ToLowerInvariant();
        if (normalizedMode is not ("area" or "class" or "region" or "score"))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("FilterMode must be Area/Class/Region/Score"));
        }

        var filtered = normalizedMode switch
        {
            "area" => detections.Where(d => d.Area >= minArea && d.Area <= maxArea),
            "class" => targetClasses.Count == 0 ? detections : detections.Where(d => targetClasses.Contains(d.Label)),
            "region" => region.Width > 0 && region.Height > 0
                ? detections.Where(d => IsCenterInsideRegion(d, region))
                : Enumerable.Empty<DetectionResultValue>(),
            "score" => detections.Where(d => d.Confidence >= minScore),
            _ => Enumerable.Empty<DetectionResultValue>()
        };

        // Apply score threshold as a common post-filter if configured.
        if (minScore > 0 && !mode.Equals("score", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(d => d.Confidence >= minScore);
        }

        var resultDetections = filtered.ToList();
        var outputList = new DetectionListValue(resultDetections);

        if (TryGetInputImage(inputs, out var imageWrapper) && imageWrapper != null)
        {
            var src = imageWrapper.GetMat();
            if (!src.Empty())
            {
                var incomingVisualizationDetections = BuildVisualizationDetections(detections, minScore);
                var keptVisualizationDetections = BuildVisualizationDetections(resultDetections, minScore);
                var resultImage = src.Clone();
                DrawDetections(resultImage, incomingVisualizationDetections, new Scalar(255, 120, 0), 1, "IN");

                if (region.Width > 0 && region.Height > 0)
                {
                    var drawRegion = ClampRect(region, resultImage.Width, resultImage.Height);
                    Cv2.Rectangle(resultImage, drawRegion, new Scalar(255, 200, 0), 1);
                }

                DrawDetections(resultImage, keptVisualizationDetections, new Scalar(0, 255, 0), 2, "KEEP");

                var output = CreateImageOutput(resultImage, new Dictionary<string, object>
                {
                    { "Detections", outputList },
                    { "ReceivedCount", detections.Count },
                    { "Count", outputList.Count },
                    { "ReceivedVisualizationCount", incomingVisualizationDetections.Count },
                    { "VisualizationCount", keptVisualizationDetections.Count }
                });

                return Task.FromResult(OperatorExecutionOutput.Success(output));
            }
        }

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Detections", outputList },
            { "ReceivedCount", detections.Count },
            { "Count", outputList.Count }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "FilterMode", "Area");
        var validModes = new[] { "Area", "Class", "Region", "Score" };
        if (!validModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("FilterMode must be Area/Class/Region/Score");
        }

        var minScore = GetDoubleParam(@operator, "MinScore", 0.0);
        if (minScore < 0 || minScore > 1)
        {
            return ValidationResult.Invalid("MinScore must be within [0, 1]");
        }

        var minArea = GetDoubleParam(@operator, "MinArea", 0, 0);
        var maxArea = GetDoubleParam(@operator, "MaxArea", 9999999, 0);
        if (minArea > maxArea)
        {
            return ValidationResult.Invalid("MinArea must be less than or equal to MaxArea");
        }

        return ValidationResult.Valid();
    }

    private static bool IsCenterInsideRegion(DetectionResultValue detection, Rect region)
    {
        if (region.Width <= 0 || region.Height <= 0)
        {
            return false;
        }

        var left = region.X;
        var top = region.Y;
        var right = region.X + region.Width;
        var bottom = region.Y + region.Height;

        var centerX = detection.CenterX;
        var centerY = detection.CenterY;
        return centerX >= left && centerY >= top && centerX < right && centerY < bottom;
    }

    private static Rect ClampRect(Rect rect, int width, int height)
    {
        var x = Math.Clamp(rect.X, 0, width - 1);
        var y = Math.Clamp(rect.Y, 0, height - 1);
        var w = Math.Clamp(rect.Width, 0, width - x);
        var h = Math.Clamp(rect.Height, 0, height - y);
        return new Rect(x, y, w, h);
    }

    private static void DrawDetections(
        Mat image,
        IEnumerable<DetectionResultValue> detections,
        Scalar color,
        int thickness,
        string tag)
    {
        foreach (var detection in detections)
        {
            var rect = new Rect((int)Math.Round(detection.X), (int)Math.Round(detection.Y), (int)Math.Round(detection.Width), (int)Math.Round(detection.Height));
            rect = ClampRect(rect, image.Width, image.Height);
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                continue;
            }

            Cv2.Rectangle(image, rect, color, thickness);
            var text = $"{tag}:{detection.Label} {detection.Confidence:P0}";
            Cv2.PutText(image, text, new Point(rect.X, Math.Max(12, rect.Y - 4)), HersheyFonts.HersheySimplex, 0.4, color, 1);
        }
    }

    private static List<DetectionResultValue> BuildVisualizationDetections(
        List<DetectionResultValue> detections,
        double minScore)
    {
        if (detections.Count == 0)
        {
            return detections;
        }

        var scoreFloor = Math.Max((float)minScore, 0.25f);
        var filtered = detections
            .Where(detection => detection.Confidence >= scoreFloor)
            .ToList();
        if (filtered.Count == 0)
        {
            filtered = detections;
        }

        var kept = new List<DetectionResultValue>();
        foreach (var group in filtered.GroupBy(detection => detection.Label ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            var groupCandidates = group
                .OrderByDescending(detection => detection.Confidence)
                .ToList();
            var removed = new bool[groupCandidates.Count];

            for (var i = 0; i < groupCandidates.Count; i++)
            {
                if (removed[i])
                {
                    continue;
                }

                kept.Add(groupCandidates[i]);
                for (var j = i + 1; j < groupCandidates.Count; j++)
                {
                    if (removed[j])
                    {
                        continue;
                    }

                    if (IoU(groupCandidates[i], groupCandidates[j]) > 0.45f)
                    {
                        removed[j] = true;
                    }
                }
            }
        }

        return kept;
    }

    private static float IoU(DetectionResultValue a, DetectionResultValue b)
    {
        var xx1 = Math.Max(a.X, b.X);
        var yy1 = Math.Max(a.Y, b.Y);
        var xx2 = Math.Min(a.X + a.Width, b.X + b.Width);
        var yy2 = Math.Min(a.Y + a.Height, b.Y + b.Height);

        var interW = Math.Max(0, xx2 - xx1);
        var interH = Math.Max(0, yy2 - yy1);
        var inter = interW * interH;

        var union = Math.Max(0, a.Width) * Math.Max(0, a.Height)
            + Math.Max(0, b.Width) * Math.Max(0, b.Height)
            - inter;
        return union <= 0 ? 0 : inter / union;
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
                if (TryParseDetection(item, out var detection))
                {
                    detections.Add(detection);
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

        if (obj is DetectionResultValue typed)
        {
            detection = typed;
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

            TryGetFloat(dict, "Confidence", out var confidence);
            var label = TryGetString(dict, "Label", out var text) ? text : "object";
            detection = new DetectionResultValue(label, confidence, x, y, w, h);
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
}


