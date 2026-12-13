// BlobLabelingOperator.cs
// Blob 分类标注算子
using System.Collections;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "Blob分类标注",
    Description = "按面积、圆度、宽高比或位置对 Blob/连通区域分类，输出标签列表并可绘制标签。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "blob-label",
    Keywords = new[] { "blob", "label", "classify connected component", "连通域标注" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "连通域特征区间分级与标签着色",
    CoreApi = "TryParseBlobInput / DetectBlobsFromImage(ApplyOtsu -> Cv2.FindContours) -> ResolveLabel -> Cv2.DrawContours",
    ImplementationStrategy = "优先消费上游传入的 Blobs 字典列表或点集轮廓；未连接时按 Otsu 或非零掩膜提取外轮廓并计算面积、圆度、外接框宽高比与质心，按选定特征优先匹配自定义 JSON 闭区间阈值（未命中时回退内置三档/二档规则）生成分类标签列表并着色标注。",
    TimeComplexity = "连接上游 Blobs 时为 O(N*T)；图像自提取时为 O(W*H + N*T)（N 为目标数，T 为自定义阈值档数）",
    TypicalLatency = "连接上游 Blobs 时 < 1 ms；1080p 图像自提取模式约 2~6 ms",
    SpaceComplexity = "O(W*H + N)",
    SuitableUseCases = new[] { "对 BlobAnalysis 输出的缺陷或零件按面积大小、圆度高低、长宽形态或上下工位分区进行自动分级打标。", "需要直观生成不同等级颜色编码标注图与分类统计清单的质检分选环节。" },
    UnsuitableUseCases = new[] { "基于多维非线性特征组合的高维统计分类或复杂纹理缺陷分类（应改用机器学习或深度学习分类算子）。" },
    KnownLimitations = new[] { "Position 分类模式仅依据质心垂直坐标 CenterY（默认按图像高度三等分为 Top/Middle/Bottom），不区分水平 X 坐标。", "连接上游 Blobs 字典时不包含原始轮廓点集，绘制标注将使用轴对齐外接矩形框代替精确轮廓线。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "用于绘制分类标注框/轮廓的底图；当未连接 Blobs 端口时，亦作为自动提取外轮廓连通域的数据源。")]
[InputPort("Blobs", "Blob结果列表", PortDataType.BlobList, IsRequired = false, Description = "BlobAnalysis.Blobs 输出的 Blob 结果列表；不是 Contour 或 Region。")]
[OutputPort("Image", "标注图像", PortDataType.Image, Description = "开启标签绘制时叠加类别颜色轮廓/外接框与类别文本的结果图像（关闭时为原图副本）。")]
[OutputPort("Labels", "分类标签列表", PortDataType.Any, Description = "每个有效 Blob 的分类结果字典列表（List<Dictionary<string, object>>，含 Index、Label、Area、Circularity、AspectRatio、CenterX、CenterY）。")]
[OutputPort("Count", "分类数量", PortDataType.Integer, Description = "参与分类并输出标签的连通区域总数量（面积 > 0 的有效条目数）。")]
[OperatorParam("LabelBy", "Label By", "enum", DefaultValue = "Area", Options = new[] { "Area|面积", "Circularity|圆度", "AspectRatio|宽高比", "Position|垂直位置" }, Description = "用于匹配阈值区间或内置规则的主分类特征（Position 模式按质心垂直坐标 CenterY 分区）。")]
[OperatorParam("Thresholds", "Thresholds", "string", DefaultValue = "[]", Description = "自定义分类区间 JSON 数组（元素含 Name、Min、Max，闭区间匹配）；为空数组时回退内置默认分档（如 Small/Medium/Large）。")]
[OperatorParam("DrawLabels", "Draw Labels", "bool", DefaultValue = true, Description = "是否在输出图像上按类别哈希颜色绘制目标轮廓（或外接矩形框）及类别名称文本。")]
[OperatorParam("ThresholdMode", "图像输入模式", "enum", DefaultValue = "Otsu", Options = new[] { "Otsu|原图自动分割", "InputBinary|前景掩码" }, Description = "仅在未连接 Blobs 时使用。原图按亮目标自动分割；掩码中非零像素为前景。")]
public class BlobLabelingOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.BlobLabeling;

    public BlobLabelingOperator(ILogger<BlobLabelingOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var labelBy = GetStringParam(@operator, "LabelBy", "Area");
        var drawLabels = GetBoolParam(@operator, "DrawLabels", true);
        var thresholdsJson = GetStringParam(@operator, "Thresholds", string.Empty);
        if (!TryParseThresholds(thresholdsJson, out var thresholds, out var thresholdError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(thresholdError ?? "Thresholds is invalid"));
        }

        List<BlobMeasurement> blobs;
        if (inputs != null && inputs.TryGetValue("Blobs", out var blobInput))
        {
            if (!TryParseBlobInput(blobInput, out blobs))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Blobs' is present but invalid"));
            }
        }
        else
        {
            var mode = GetStringParam(@operator, "ThresholdMode", "Otsu");
            blobs = DetectBlobsFromImage(src, mode.Equals("InputBinary", StringComparison.OrdinalIgnoreCase));
        }

        var result = src.Clone();
        var labels = new List<Dictionary<string, object>>();

        for (var i = 0; i < blobs.Count; i++)
        {
            var blob = blobs[i];
            if (blob.Area <= 0)
            {
                continue;
            }

            var feature = labelBy.ToLowerInvariant() switch
            {
                "circularity" => blob.Circularity,
                "aspectratio" => blob.AspectRatio,
                "position" => blob.Center.Y,
                _ => blob.Area
            };

            var label = ResolveLabel(labelBy, feature, blob.Center, src.Size(), thresholds);
            labels.Add(new Dictionary<string, object>
            {
                { "Index", i + 1 },
                { "Label", label },
                { "Area", blob.Area },
                { "Circularity", blob.Circularity },
                { "AspectRatio", blob.AspectRatio },
                { "CenterX", blob.Center.X },
                { "CenterY", blob.Center.Y }
            });

            if (drawLabels)
            {
                var color = LabelColor(label);
                if (blob.Contour.Length >= 3)
                {
                    Cv2.DrawContours(result, new[] { blob.Contour }, -1, color, 2);
                }
                else
                {
                    Cv2.Rectangle(result, blob.Rect, color, 2);
                }

                Cv2.PutText(result, label, new Point(blob.Rect.X, Math.Max(15, blob.Rect.Y - 4)), HersheyFonts.HersheySimplex, 0.5, color, 2);
            }
        }

        var output = new Dictionary<string, object>
        {
            { "Labels", labels },
            { "Count", labels.Count }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(result, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "ThresholdMode", "Otsu");
        if (!mode.Equals("Otsu", StringComparison.OrdinalIgnoreCase) &&
            !mode.Equals("InputBinary", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ThresholdMode must be Otsu or InputBinary.");
        }
        var labelBy = GetStringParam(@operator, "LabelBy", "Area");
        var valid = new[] { "Area", "Circularity", "AspectRatio", "Position" };
        if (!valid.Contains(labelBy, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("LabelBy must be Area, Circularity, AspectRatio or Position");
        }

        var thresholdsJson = GetStringParam(@operator, "Thresholds", string.Empty);
        if (!TryParseThresholds(thresholdsJson, out _, out var error))
        {
            return ValidationResult.Invalid(error ?? "Thresholds is invalid");
        }

        return ValidationResult.Valid();
    }

    private static List<BlobMeasurement> DetectBlobsFromImage(Mat src, bool inputBinary)
    {
        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        using var binary = new Mat();
        if (inputBinary)
        {
            Cv2.Compare(gray, 0, binary, CmpType.NE);
        }
        else
        {
            BlobSegmentation.ApplyOtsu(gray, binary);
        }
        Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        return contours
            .Select(CreateBlobMeasurement)
            .Where(blob => blob != null)
            .Cast<BlobMeasurement>()
            .ToList();
    }

    private static string ResolveLabel(
        string labelBy,
        double feature,
        Point2d center,
        Size imageSize,
        IReadOnlyList<LabelThreshold> thresholds)
    {
        var matched = thresholds.FirstOrDefault(threshold => feature >= threshold.Min && feature <= threshold.Max);
        if (matched != null)
        {
            return matched.Name;
        }

        switch (labelBy.ToLowerInvariant())
        {
            case "circularity":
                return feature > 0.8 ? "Round" : "Irregular";
            case "aspectratio":
                if (feature > 1.3)
                {
                    return "Wide";
                }

                if (feature < 0.7)
                {
                    return "Tall";
                }

                return "SquareLike";
            case "position":
                if (center.Y < imageSize.Height / 3.0)
                {
                    return "Top";
                }

                if (center.Y < imageSize.Height * 2.0 / 3.0)
                {
                    return "Middle";
                }

                return "Bottom";
            default:
                if (feature < 200)
                {
                    return "Small";
                }

                if (feature < 1500)
                {
                    return "Medium";
                }

                return "Large";
        }
    }

    private static Scalar LabelColor(string label)
    {
        var hash = Math.Abs(label.GetHashCode());
        var b = (byte)(50 + hash % 180);
        var g = (byte)(50 + (hash / 3) % 180);
        var r = (byte)(50 + (hash / 7) % 180);
        return new Scalar(b, g, r);
    }

    private static bool TryParseThresholds(string json, out List<LabelThreshold> thresholds, out string? error)
    {
        thresholds = new List<LabelThreshold>();
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<List<LabelThreshold>>(json);
            if (parsed == null)
            {
                return true;
            }

            foreach (var threshold in parsed)
            {
                if (threshold == null ||
                    string.IsNullOrWhiteSpace(threshold.Name) ||
                    !double.IsFinite(threshold.Min) ||
                    !double.IsFinite(threshold.Max) ||
                    threshold.Min > threshold.Max)
                {
                    error = "Thresholds must be a JSON array of { Name, Min, Max } with finite values and Min <= Max";
                    return false;
                }
            }

            thresholds = parsed;
            return true;
        }
        catch
        {
            error = "Thresholds must be a valid JSON array";
            return false;
        }
    }

    private static BlobMeasurement? CreateBlobMeasurement(Point[] contour)
    {
        var area = Cv2.ContourArea(contour);
        if (area <= 0)
        {
            return null;
        }

        var perimeter = Math.Max(1e-6, Cv2.ArcLength(contour, true));
        var circularity = 4 * Math.PI * area / (perimeter * perimeter);
        var rect = Cv2.BoundingRect(contour);
        var moments = Cv2.Moments(contour);
        var center = new Point2d(moments.M10 / moments.M00, moments.M01 / moments.M00);
        var aspectRatio = rect.Width / (double)Math.Max(1, rect.Height);
        return new BlobMeasurement(contour, rect, center, area, circularity, aspectRatio);
    }

    private static bool TryParseBlobInput(object? raw, out List<BlobMeasurement> blobs)
    {
        blobs = new List<BlobMeasurement>();
        if (raw == null)
        {
            return false;
        }

        if (raw is IEnumerable<object> enumerable)
        {
            var hasItems = false;
            foreach (var item in enumerable)
            {
                hasItems = true;
                if (TryParseBlobItem(item, out var blob))
                {
                    blobs.Add(blob);
                }
            }

            return !hasItems || blobs.Count > 0;
        }

        if (!TryParseBlobItem(raw, out var singleBlob))
        {
            return false;
        }
        blobs.Add(singleBlob);
        return true;
    }

    private static bool TryParseBlobItem(object? raw, out BlobMeasurement blob)
    {
        blob = default!;
        if (raw == null)
        {
            return false;
        }

        if (raw is Point[] contour)
        {
            var parsed = CreateBlobMeasurement(contour);
            if (parsed == null)
            {
                return false;
            }

            blob = parsed;
            return true;
        }

        if (raw is IDictionary<string, object> dict)
        {
            return TryParseBlobDictionary(dict, out blob);
        }

        if (raw is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0, StringComparer.OrdinalIgnoreCase);
            return TryParseBlobDictionary(normalized, out blob);
        }

        return false;
    }

    private static bool TryParseBlobDictionary(IDictionary<string, object> dict, out BlobMeasurement blob)
    {
        blob = default!;
        if (!TryGetDouble(dict, "X", out var x) ||
            !TryGetDouble(dict, "Y", out var y) ||
            !TryGetDouble(dict, "Width", out var width) ||
            !TryGetDouble(dict, "Height", out var height))
        {
            return false;
        }

        var rect = new Rect((int)Math.Round(x), (int)Math.Round(y), Math.Max(1, (int)Math.Round(width)), Math.Max(1, (int)Math.Round(height)));
        var area = TryGetDouble(dict, "Area", out var explicitArea) ? explicitArea : rect.Width * rect.Height;
        var circularity = TryGetDouble(dict, "Circularity", out var explicitCircularity)
            ? explicitCircularity
            : EstimateRectangularCircularity(rect);
        var aspectRatio = TryGetDouble(dict, "AspectRatio", out var explicitAspectRatio)
            ? explicitAspectRatio
            : rect.Width / (double)Math.Max(1, rect.Height);
        var center = TryGetDouble(dict, "CenterX", out var centerX) && double.IsFinite(centerX) &&
                     TryGetDouble(dict, "CenterY", out var centerY) && double.IsFinite(centerY)
            ? new Point2d(centerX, centerY)
            : new Point2d(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

        blob = new BlobMeasurement(Array.Empty<Point>(), rect, center, area, circularity, aspectRatio);
        return area > 0;
    }

    private static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw))
        {
            raw = dict.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
        }

        if (raw == null)
        {
            return false;
        }

        return raw switch
        {
            double d => (value = d) == d,
            float f => (value = f) == f,
            int i => (value = i) == i,
            long l => (value = l) == l,
            _ => double.TryParse(raw.ToString(), out value)
        };
    }

    private static double EstimateRectangularCircularity(Rect rect)
    {
        var area = (double)rect.Width * rect.Height;
        var perimeter = 2.0 * (rect.Width + rect.Height);
        return perimeter <= 1e-6 ? 0 : 4 * Math.PI * area / (perimeter * perimeter);
    }

    private sealed record LabelThreshold(string Name, double Min, double Max);
    private sealed record BlobMeasurement(Point[] Contour, Rect Rect, Point2d Center, double Area, double Circularity, double AspectRatio);
}
