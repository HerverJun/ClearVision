// PointSetToolOperator.cs
// 点集工具算子
// 对点集执行合并、排序、筛选与几何运算
// 作者：蘅芜君
using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "点集工具",
    Description = "合并、排序、过滤点列表并计算集合属性。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "point-set",
    Keywords = new[] { "point set", "sort points", "convex hull", "bounding rect" }
)]
[AlgorithmInfo(
    Name = "二维点集拼接、排序、轴对齐裁剪与凸包/包围盒计算",
    CoreApi = "Position 集合变换 + LINQ 排序过滤 + OpenCvSharp.Cv2.ConvexHull",
    ImplementationStrategy = "解析 Points1 并合并可选的 Points2，按所选模式执行透传合并、坐标/原点距离排序、矩形边界框过滤、整数化凸包提取或外接矩形四角点生成，同时计算结果点集的质心与轴对齐包围盒。",
    TimeComplexity = "合并/过滤/包围盒 O(N)；排序与凸包 O(N log N)，N 为合并后总点数",
    TypicalLatency = "< 0.3 ms（千点以内）",
    SpaceComplexity = "O(N)",
    SuitableUseCases = new[] { "多路边缘点、角点或质心点集的合并、按 X/Y 顺序重排与有效视场范围裁剪。", "提取离散特征点群的外轮廓凸包顶点或最小轴对齐外接矩形及几何中心。" },
    UnsuitableUseCases = new[] { "要求保持亚像素浮点精度的凸包计算（ConvexHull 内部会先四舍五入为整数像素坐标）。", "最小面积旋转外接矩形（MinAreaRect）或三维点云处理。" },
    KnownLimitations = new[] { "Points1 必须包含至少 1 个可解析的有效二维点，传入空点集将直接报错。", "BoundingRect 模式下若所有点共线导致外接矩形宽或高为 0，结果点集 Points 将返回空列表。" },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[InputPort("Points1", "点集 1", PortDataType.PointList, IsRequired = true, Description = "主输入二维点列表（必填且至少含一个有效点），支持 Position、OpenCvSharp.Point 或含 X/Y 键的字典序列。")]
[InputPort("Points2", "点集 2", PortDataType.PointList, IsRequired = false, Description = "可选的第二路二维点列表；提供非空点集时会先追加到点集 1 尾部再执行后续操作。")]
[OutputPort("Points", "结果点集", PortDataType.PointList, Description = "按 Operation 处理后输出的二维点列表（List<Position>）。")]
[OutputPort("Count", "点数量", PortDataType.Integer, Description = "输出点集 Points 中包含的二维点总数。")]
[OutputPort("Center", "中心点", PortDataType.Point, Description = "结果点集所有点 X、Y 坐标算术平均得到的质心（Position）；结果为空时输出 (0, 0)。")]
[OutputPort("BoundingBox", "包围盒", PortDataType.Rectangle, Description = "结果点集的轴对齐外接矩形字典（含整型 X、Y、Width、Height 字段）。")]
[OperatorParam("Operation", "Operation", "enum", DefaultValue = "Merge", Options = new[] { "Merge|合并点集", "Sort|坐标排序", "Filter|范围过滤", "ConvexHull|计算凸包", "BoundingRect|外接矩形顶点" }, Description = "对合并后点集执行的几何处理操作；BoundingRect 模式会将输出点集替换为外接矩形的 4 个角点。")]
[OperatorParam("SortBy", "Sort By", "enum", DefaultValue = "X", Options = new[] { "X|按X坐标", "Y|按Y坐标", "Distance|按原点距离" }, Description = "Sort 模式下的升序排序依据：按 X 优先、按 Y 优先或按距坐标原点 (0,0) 的欧氏距离平方升序。")]
[OperatorParam("FilterMinX", "Filter Min X", "double", DefaultValue = -1000000000.0, Description = "Filter 模式下允许保留的最小 X 坐标下限（含边界）。")]
[OperatorParam("FilterMinY", "Filter Min Y", "double", DefaultValue = -1000000000.0, Description = "Filter 模式下允许保留的最小 Y 坐标下限（含边界）。")]
[OperatorParam("FilterMaxX", "Filter Max X", "double", DefaultValue = 1000000000.0, Description = "Filter 模式下允许保留的最大 X 坐标上限（含边界）。")]
[OperatorParam("FilterMaxY", "Filter Max Y", "double", DefaultValue = 1000000000.0, Description = "Filter 模式下允许保留的最大 Y 坐标上限（含边界）。")]
public class PointSetToolOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PointSetTool;

    public PointSetToolOperator(ILogger<PointSetToolOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetPoints(inputs, "Points1", out var points))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Points1 is required"));
        }

        if (TryGetPoints(inputs, "Points2", out var points2))
        {
            points.AddRange(points2);
        }

        var operation = GetStringParam(@operator, "Operation", "Merge");
        var sortBy = GetStringParam(@operator, "SortBy", "X");
        var minX = GetDoubleParam(@operator, "FilterMinX", -1000000000.0);
        var minY = GetDoubleParam(@operator, "FilterMinY", -1000000000.0);
        var maxX = GetDoubleParam(@operator, "FilterMaxX", 1000000000.0);
        var maxY = GetDoubleParam(@operator, "FilterMaxY", 1000000000.0);

        List<Position> resultPoints = operation.ToLowerInvariant() switch
        {
            "merge" => points,
            "sort" => SortPoints(points, sortBy),
            "filter" => points.Where(p => p.X >= minX && p.X <= maxX && p.Y >= minY && p.Y <= maxY).ToList(),
            "convexhull" => BuildConvexHull(points),
            "boundingrect" => BuildBoundingRectPoints(points),
            _ => points
        };

        var center = resultPoints.Count > 0
            ? new Position(resultPoints.Average(p => p.X), resultPoints.Average(p => p.Y))
            : new Position(0, 0);

        var rect = BuildBoundingRect(resultPoints);
        var output = new Dictionary<string, object>
        {
            { "Points", resultPoints },
            { "Count", resultPoints.Count },
            { "Center", center },
            { "BoundingBox", new Dictionary<string, object> { { "X", rect.X }, { "Y", rect.Y }, { "Width", rect.Width }, { "Height", rect.Height } } }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var operation = GetStringParam(@operator, "Operation", "Merge");
        var validOps = new[] { "Merge", "Sort", "Filter", "ConvexHull", "BoundingRect" };
        if (!validOps.Contains(operation, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Operation must be Merge, Sort, Filter, ConvexHull or BoundingRect");
        }

        var sortBy = GetStringParam(@operator, "SortBy", "X");
        var validSort = new[] { "X", "Y", "Distance" };
        if (!validSort.Contains(sortBy, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("SortBy must be X, Y or Distance");
        }

        return ValidationResult.Valid();
    }

    private static List<Position> SortPoints(List<Position> points, string sortBy)
    {
        return sortBy.ToLowerInvariant() switch
        {
            "y" => points.OrderBy(p => p.Y).ThenBy(p => p.X).ToList(),
            "distance" => points.OrderBy(p => p.X * p.X + p.Y * p.Y).ToList(),
            _ => points.OrderBy(p => p.X).ThenBy(p => p.Y).ToList()
        };
    }

    private static List<Position> BuildConvexHull(List<Position> points)
    {
        if (points.Count < 3)
        {
            return points;
        }

        var pts = points.Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))).ToArray();
        var hull = Cv2.ConvexHull(pts);
        return hull.Select(p => new Position(p.X, p.Y)).ToList();
    }

    private static List<Position> BuildBoundingRectPoints(List<Position> points)
    {
        var rect = BuildBoundingRect(points);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return new List<Position>();
        }

        return new List<Position>
        {
            new(rect.X, rect.Y),
            new(rect.X + rect.Width, rect.Y),
            new(rect.X + rect.Width, rect.Y + rect.Height),
            new(rect.X, rect.Y + rect.Height)
        };
    }

    private static Rect BuildBoundingRect(List<Position> points)
    {
        if (points.Count == 0)
        {
            return new Rect(0, 0, 0, 0);
        }

        var minX = (int)Math.Floor(points.Min(p => p.X));
        var minY = (int)Math.Floor(points.Min(p => p.Y));
        var maxX = (int)Math.Ceiling(points.Max(p => p.X));
        var maxY = (int)Math.Ceiling(points.Max(p => p.Y));
        return new Rect(minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY));
    }

    private static bool TryGetPoints(Dictionary<string, object>? inputs, string key, out List<Position> points)
    {
        points = new List<Position>();
        if (inputs == null || !inputs.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        if (raw is IEnumerable<Position> typed)
        {
            points = typed.ToList();
            return points.Count > 0;
        }

        if (raw is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                if (TryParsePoint(item, out var p))
                {
                    points.Add(p);
                }
            }
        }

        return points.Count > 0;
    }

    private static bool TryParsePoint(object? raw, out Position point)
    {
        point = new Position(0, 0);
        if (raw == null)
        {
            return false;
        }

        if (raw is Position p)
        {
            point = p;
            return true;
        }

        if (raw is Point cvPoint)
        {
            point = new Position(cvPoint.X, cvPoint.Y);
            return true;
        }

        if (raw is IDictionary<string, object> dict &&
            TryGetDouble(dict, "X", out var x) &&
            TryGetDouble(dict, "Y", out var y))
        {
            point = new Position(x, y);
            return true;
        }

        if (raw is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(e => e.Key != null)
                .ToDictionary(e => e.Key!.ToString() ?? string.Empty, e => e.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);
            return TryParsePoint(normalized, out point);
        }

        return false;
    }

    private static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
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
}
