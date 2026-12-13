using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "轮廓极值",
    Description = "在指定方向上查找轮廓极值点。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "contour-extrema",
    Keywords = new[] { "Contour", "Extrema", "Min", "Max", "Boundary" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "定向轮廓极值扫描",
    CoreApi = "轮廓点集 -> 坐标轴投影/参考点欧氏距离 -> 确定性平局排序 -> 可视化绘制 (OpenCvSharp)",
    ImplementationStrategy = "将每个轮廓点投影到选定坐标轴或计算其到参考点的欧氏距离，并通过稳定的多级次序打破平局以提取极小值点与极大值点，保证重复测量的一致性。",
    TimeComplexity = "O(N log N)，其中 N 为输入轮廓点数",
    TypicalLatency = "22 个合成 Golden 基准用例平均 0.244 ms，最大 1.171 ms",
    SpaceComplexity = "O(N)，另加轮廓包围盒尺寸的可视化画布内存",
    SuitableUseCases = new[]
    {
        "在已知轮廓点集上提取最左/最右、最上/最下或距参考点最近/最远的边界极值点。",
        "存在共线或重复极值点、需要确定性平局决胜规则的下游几何尺寸测量。"
    },
    UnsuitableUseCases = new[]
    {
        "直接从原始图像提取轮廓（须先串联轮廓检测算子输出轮廓点集）。",
        "超出离散轮廓采样点精度的亚像素曲线拟合或曲率极值估计。"
    },
    KnownLimitations = new[]
    {
        "当 Direction 未提供或为未知字符串时，默认按水平方向（horizontal / X 轴）计算极值。",
        "distance 模式必须提供 ReferencePoint 输入，且仅计算点到参考点的欧氏距离极值。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Contour", "输入轮廓", PortDataType.Any, IsRequired = true, Description = "非空轮廓点集，支持 Point[]、Point2f[]、IEnumerable<Point> 或 IEnumerable<Point2f>。")]
[InputPort("Direction", "搜索方向", PortDataType.String, IsRequired = false, Description = "极值统计方向字符串，支持 horizontal（或 x，默认）、vertical（或 y）及 distance（到参考点距离）。")]
[InputPort("ReferencePoint", "参考点", PortDataType.Any, IsRequired = false, Description = "可选参考点（Point 或 Point2f）；当 Direction 为 distance 时必填，用于计算最近与最远轮廓点。")]
[OutputPort("ExtremaPoints", "极值点列表", PortDataType.Any, Description = "极值点列表（List<Point2f>），依次包含极小值点与极大值点（两点重合时仅含 1 个点）。")]
[OutputPort("MinPoint", "极小值点", PortDataType.Any, Description = "选定方向或距离度量下的极小值轮廓点坐标（Point2f）。")]
[OutputPort("MaxPoint", "极大值点", PortDataType.Any, Description = "选定方向或距离度量下的极大值轮廓点坐标（Point2f）。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "按轮廓包围盒自适应生成的黑底可视化图，绘制轮廓折线并标注红/绿 MIN 与 MAX 极值点。")]
[OutputPort("MinValue", "极小值", PortDataType.Float, Description = "极小值点对应的投影坐标值或到参考点的最小欧氏距离（单位：px）。")]
[OutputPort("MaxValue", "极大值", PortDataType.Float, Description = "极大值点对应的投影坐标值或到参考点的最大欧氏距离（单位：px）。")]
public class ContourExtremaOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ContourExtrema;

    public ContourExtremaOperator(ILogger<ContourExtremaOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        if (!TryGetContour(inputs, out var contour) || contour == null || contour.Count == 0)
            return Task.FromResult(OperatorExecutionOutput.Failure("Contour must contain at least one point."));

        string direction = GetString(inputs, "Direction", "horizontal").ToLowerInvariant();

        Point2f? refPoint = null;
        if (inputs?.TryGetValue("ReferencePoint", out var rp) == true)
        {
            if (rp is Point2f p2f)
            {
                refPoint = p2f;
            }
            else if (rp is Point p)
            {
                refPoint = new Point2f(p.X, p.Y);
            }
        }

        if (direction == "distance" && !refPoint.HasValue)
            return Task.FromResult(OperatorExecutionOutput.Failure("ReferencePoint is required when Direction is 'distance'."));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var results = ComputeExtrema(contour, direction, refPoint);
        stopwatch.Stop();

        int padding = 50;
        var bbox = Cv2.BoundingRect(contour.Select(ToPoint).ToArray());
        int w = Math.Max(400, bbox.Width + padding * 2);
        int h = Math.Max(300, bbox.Height + padding * 2);

        var vis = new Mat(h, w, MatType.CV_8UC3, Scalar.Black);
        var shiftedContour = contour
            .Select(p => new Point((int)Math.Round(p.X - bbox.X + padding), (int)Math.Round(p.Y - bbox.Y + padding)))
            .ToArray();

        if (shiftedContour.Length > 1)
        {
            Cv2.Polylines(vis, new[] { shiftedContour }, false, Scalar.White, 2);
        }
        else
        {
            Cv2.Circle(vis, shiftedContour[0], 3, Scalar.White, -1);
        }

        var minPt = results.MinPoint;
        var maxPt = results.MaxPoint;
        var shiftedMin = new Point((int)Math.Round(minPt.X - bbox.X + padding), (int)Math.Round(minPt.Y - bbox.Y + padding));
        var shiftedMax = new Point((int)Math.Round(maxPt.X - bbox.X + padding), (int)Math.Round(maxPt.Y - bbox.Y + padding));

        Cv2.Circle(vis, shiftedMin, 6, new Scalar(0, 0, 255), -1);
        Cv2.Circle(vis, shiftedMax, 6, new Scalar(0, 255, 0), -1);
        Cv2.PutText(vis, "MIN", new Point(shiftedMin.X + 8, shiftedMin.Y), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 0, 255), 1);
        Cv2.PutText(vis, "MAX", new Point(shiftedMax.X + 8, shiftedMax.Y), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 0), 1);

        if (refPoint.HasValue)
        {
            var shiftedRef = new Point(
                (int)Math.Round(refPoint.Value.X - bbox.X + padding),
                (int)Math.Round(refPoint.Value.Y - bbox.Y + padding));
            Cv2.Circle(vis, shiftedRef, 5, new Scalar(255, 0, 255), -1);
            Cv2.Line(vis, shiftedRef, shiftedMin, new Scalar(0, 0, 255), 1, LineTypes.Link8);
            Cv2.Line(vis, shiftedRef, shiftedMax, new Scalar(0, 255, 0), 1, LineTypes.Link8);
        }

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(vis, new Dictionary<string, object>
        {
            { "ExtremaPoints", results.AllExtrema },
            { "MinPoint", results.MinPoint },
            { "MaxPoint", results.MaxPoint },
            { "MinValue", results.MinValue },
            { "MaxValue", results.MaxValue },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        })));
    }

    private static ExtremaResult ComputeExtrema(List<Point2f> contour, string direction, Point2f? refPoint)
    {
        var values = contour
            .Select(pt => (Point: pt, Value: GetExtremaValue(pt, direction, refPoint)))
            .ToList();

        var minPoint = OrderExtrema(values, direction, descending: false).First();
        var maxPoint = OrderExtrema(values, direction, descending: true).First();

        return new ExtremaResult
        {
            MinPoint = minPoint.Point,
            MaxPoint = maxPoint.Point,
            MinValue = minPoint.Value,
            MaxValue = maxPoint.Value,
            AllExtrema = AreSamePoint(minPoint.Point, maxPoint.Point)
                ? new List<Point2f> { minPoint.Point }
                : new List<Point2f> { minPoint.Point, maxPoint.Point }
        };
    }

    private static double GetExtremaValue(Point2f pt, string direction, Point2f? refPoint)
    {
        return direction switch
        {
            "horizontal" or "x" => pt.X,
            "vertical" or "y" => pt.Y,
            "distance" when refPoint.HasValue => Distance(pt, refPoint.Value),
            _ => pt.X
        };
    }

    private static IOrderedEnumerable<(Point2f Point, double Value)> OrderExtrema(
        IEnumerable<(Point2f Point, double Value)> values,
        string direction,
        bool descending)
    {
        return direction switch
        {
            "vertical" or "y" => descending
                ? values.OrderByDescending(v => v.Value).ThenByDescending(v => v.Point.X).ThenByDescending(v => v.Point.Y)
                : values.OrderBy(v => v.Value).ThenBy(v => v.Point.X).ThenBy(v => v.Point.Y),
            "distance" => descending
                ? values.OrderByDescending(v => v.Value).ThenByDescending(v => v.Point.X).ThenByDescending(v => v.Point.Y)
                : values.OrderBy(v => v.Value).ThenBy(v => v.Point.X).ThenBy(v => v.Point.Y),
            _ => descending
                ? values.OrderByDescending(v => v.Value).ThenByDescending(v => v.Point.Y).ThenByDescending(v => v.Point.X)
                : values.OrderBy(v => v.Value).ThenBy(v => v.Point.Y).ThenBy(v => v.Point.X)
        };
    }

    private static bool AreSamePoint(Point2f a, Point2f b)
    {
        return Math.Abs(a.X - b.X) < 1e-6f && Math.Abs(a.Y - b.Y) < 1e-6f;
    }

    private static double Distance(Point2f a, Point2f b)
    {
        return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    }

    private bool TryGetContour(Dictionary<string, object>? inputs, out List<Point2f>? contour)
    {
        contour = null;
        if (inputs?.TryGetValue("Contour", out var val) != true || val == null)
            return false;

        if (val is IEnumerable<Point2f> pts2f)
        { contour = pts2f.ToList(); return true; }
        if (val is IEnumerable<Point> pts)
        { contour = pts.Select(p => new Point2f(p.X, p.Y)).ToList(); return true; }
        if (val is Point[] arr)
        { contour = arr.Select(p => new Point2f(p.X, p.Y)).ToList(); return true; }
        if (val is Point2f[] arr2f)
        { contour = arr2f.ToList(); return true; }
        return false;
    }

    private static Point ToPoint(Point2f point)
    {
        return new Point((int)Math.Round(point.X), (int)Math.Round(point.Y));
    }

    private string GetString(Dictionary<string, object>? inputs, string key, string defaultVal) =>
        inputs?.TryGetValue(key, out var v) == true ? v?.ToString() ?? defaultVal : defaultVal;

    public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
}

public class ExtremaResult
{
    public Point2f MinPoint { get; set; }
    public Point2f MaxPoint { get; set; }
    public double MinValue { get; set; }
    public double MaxValue { get; set; }
    public List<Point2f> AllExtrema { get; set; } = new();
}
