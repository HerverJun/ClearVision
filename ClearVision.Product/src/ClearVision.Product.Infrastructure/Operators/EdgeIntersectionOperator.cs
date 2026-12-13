// EdgeIntersectionOperator.cs
// 边线交点算子
// 计算两条边线或线段的交点坐标
using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "边线交点",
    Description = "计算两条直线的交点和夹角。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "intersection",
    Keywords = new[] { "intersection", "cross point", "line angle" }
)]
[AlgorithmInfo(
    Name = "二维直线与线段解析求交",
    CoreApi = "二维向量叉积行列式求交 + 方向余弦锐角计算 + 跨立试验线段相交判定",
    ImplementationStrategy = "将两条非退化线段转换为方向向量，利用向量点积求取 0~90° 锐角/直角夹角，通过二阶行列式解析计算无限延长线交点，并结合叉积方向（Orientation）与包围盒边界判定有限线段是否实际相交。",
    TimeComplexity = "O(1)（常数级解析几何计算）",
    TypicalLatency = "< 0.05 ms（纯标量几何运算）",
    SpaceComplexity = "O(1)（常数额外空间）",
    SuitableUseCases = new[]
    {
        "两条拟合边线或卡尺边缘直线的角点定位与拐角夹角测量。",
        "零件基准边延长线虚拟交点构造及下游位姿基准点提取。"
    },
    UnsuitableUseCases = new[]
    {
        "两条近乎平行或共线边线的交点定位（行列式接近零时交点数值对噪声极敏感）。",
        "多条直线簇的全局最小二乘交点拟合（本算子仅处理两条输入直线）。"
    },
    KnownLimitations = new[]
    {
        "当两直线平行或重合（行列式绝对值 <= 1e-9）时，HasIntersection 为 false，Point 固定输出 (0, 0)。",
        "SegmentOnly 模式下即使有限线段不相交（HasIntersection=false），Point 仍携带无限延长线理论交点坐标。",
        "输出夹角 Angle 始终折算到 [0°, 90°] 区间，不区分有向旋转方向。"
    }
)]
[InputPort("Line1", "直线1", PortDataType.LineData, IsRequired = true, Description = "第一条输入直线段（支持 LineData 或含 StartX/StartY/EndX/EndY 的字典），长度须大于 1e-6。")]
[InputPort("Line2", "直线2", PortDataType.LineData, IsRequired = true, Description = "第二条输入直线段（支持 LineData 或含 StartX/StartY/EndX/EndY 的字典），长度须大于 1e-6。")]
[OutputPort("Point", "Point", PortDataType.Point, Description = "两条直线无限延长线的交点坐标 Position(X, Y)；两线平行时输出 (0, 0)。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "两条直线之间的锐角或直角夹角（单位：°，范围 0~90）。")]
[OutputPort("HasIntersection", "是否相交", PortDataType.Boolean, Description = "在当前 IntersectionMode 规则下是否存在有效交点（无限直线非平行或有限线段实际相交）。")]
[OutputPort("SegmentsIntersect", "线段是否相交", PortDataType.Boolean, Description = "两条输入有限线段在各自端点范围内是否实际相交（含端点接触）。")]
[OperatorParam("IntersectionMode", "Intersection Mode", "enum", DefaultValue = "InfiniteLine", Options = new[] { "InfiniteLine|无限延长线", "SegmentOnly|仅限线段内" }, Description = "交点有效性判定模式：InfiniteLine 按无限延长线判定，SegmentOnly 要求交点落在两线段内部。")]
public class EdgeIntersectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.EdgeIntersection;

    public EdgeIntersectionOperator(ILogger<EdgeIntersectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Line1 and Line2 are required"));
        }

        if (!inputs.TryGetValue("Line1", out var line1Obj) || !TryParseLine(line1Obj, out var line1))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Line1' is missing or invalid"));
        }

        if (!inputs.TryGetValue("Line2", out var line2Obj) || !TryParseLine(line2Obj, out var line2))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Line2' is missing or invalid"));
        }

        if (line1.Length <= 1e-6f || line2.Length <= 1e-6f)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Line1 and Line2 must be non-degenerate line segments"));
        }

        var intersectionMode = GetStringParam(@operator, "IntersectionMode", "InfiniteLine");

        var v1x = line1.EndX - line1.StartX;
        var v1y = line1.EndY - line1.StartY;
        var v2x = line2.EndX - line2.StartX;
        var v2y = line2.EndY - line2.StartY;

        var norm1 = Math.Sqrt(v1x * v1x + v1y * v1y);
        var norm2 = Math.Sqrt(v2x * v2x + v2y * v2y);
        var angle = 0.0;
        if (norm1 > 1e-9 && norm2 > 1e-9)
        {
            var cos = Math.Clamp((v1x * v2x + v1y * v2y) / (norm1 * norm2), -1.0, 1.0);
            angle = Math.Acos(cos) * 180.0 / Math.PI;
            if (angle > 90)
            {
                angle = 180 - angle;
            }
        }

        var denominator = (line1.StartX - line1.EndX) * (line2.StartY - line2.EndY) -
                          (line1.StartY - line1.EndY) * (line2.StartX - line2.EndX);
        var hasLineIntersection = Math.Abs(denominator) > 1e-9;

        Position intersection;
        if (hasLineIntersection)
        {
            var pxNumerator = (line1.StartX * line1.EndY - line1.StartY * line1.EndX) * (line2.StartX - line2.EndX) -
                              (line1.StartX - line1.EndX) * (line2.StartX * line2.EndY - line2.StartY * line2.EndX);
            var pyNumerator = (line1.StartX * line1.EndY - line1.StartY * line1.EndX) * (line2.StartY - line2.EndY) -
                              (line1.StartY - line1.EndY) * (line2.StartX * line2.EndY - line2.StartY * line2.EndX);
            intersection = new Position(pxNumerator / denominator, pyNumerator / denominator);
        }
        else
        {
            intersection = new Position(0, 0);
        }

        var segmentsIntersect = hasLineIntersection && DoSegmentsIntersect(line1, line2);
        var hasIntersection = intersectionMode.Equals("SegmentOnly", StringComparison.OrdinalIgnoreCase)
            ? segmentsIntersect
            : hasLineIntersection;

        var output = new Dictionary<string, object>
        {
            { "Point", intersection },
            { "Angle", angle },
            { "HasIntersection", hasIntersection },
            { "SegmentsIntersect", segmentsIntersect }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "IntersectionMode", "InfiniteLine");
        if (!mode.Equals("InfiniteLine", StringComparison.OrdinalIgnoreCase) &&
            !mode.Equals("SegmentOnly", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("IntersectionMode must be InfiniteLine or SegmentOnly");
        }

        return ValidationResult.Valid();
    }

    private static bool TryParseLine(object? raw, out LineData line)
    {
        line = new LineData();
        if (raw == null)
        {
            return false;
        }

        if (raw is LineData data)
        {
            line = data;
            return true;
        }

        if (raw is IDictionary<string, object> dict)
        {
            if (TryGetFloat(dict, "StartX", out var x1) &&
                TryGetFloat(dict, "StartY", out var y1) &&
                TryGetFloat(dict, "EndX", out var x2) &&
                TryGetFloat(dict, "EndY", out var y2))
            {
                line = new LineData(x1, y1, x2, y2);
                return true;
            }
        }

        if (raw is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0f, StringComparer.OrdinalIgnoreCase);
            return TryParseLine(normalized, out line);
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

    private static bool DoSegmentsIntersect(LineData first, LineData second)
    {
        var a = new Position(first.StartX, first.StartY);
        var b = new Position(first.EndX, first.EndY);
        var c = new Position(second.StartX, second.StartY);
        var d = new Position(second.EndX, second.EndY);

        var orientation1 = Orientation(a, b, c);
        var orientation2 = Orientation(a, b, d);
        var orientation3 = Orientation(c, d, a);
        var orientation4 = Orientation(c, d, b);

        if (((orientation1 > 0 && orientation2 < 0) || (orientation1 < 0 && orientation2 > 0)) &&
            ((orientation3 > 0 && orientation4 < 0) || (orientation3 < 0 && orientation4 > 0)))
        {
            return true;
        }

        return Math.Abs(orientation1) <= 1e-9 && OnSegment(a, c, b) ||
               Math.Abs(orientation2) <= 1e-9 && OnSegment(a, d, b) ||
               Math.Abs(orientation3) <= 1e-9 && OnSegment(c, a, d) ||
               Math.Abs(orientation4) <= 1e-9 && OnSegment(c, b, d);
    }

    private static double Orientation(Position a, Position b, Position c)
    {
        return ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));
    }

    private static bool OnSegment(Position a, Position p, Position b)
    {
        return p.X >= Math.Min(a.X, b.X) - 1e-9 &&
               p.X <= Math.Max(a.X, b.X) + 1e-9 &&
               p.Y >= Math.Min(a.Y, b.Y) - 1e-9 &&
               p.Y <= Math.Max(a.Y, b.Y) + 1e-9;
    }
}
