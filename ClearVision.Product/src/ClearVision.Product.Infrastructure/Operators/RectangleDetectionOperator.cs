// RectangleDetectionOperator.cs
// 矩形检测算子
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "矩形检测",
    Description = "根据轮廓检测矩形/四边形目标。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "rectangle",
    Keywords = new[] { "rectangle", "quadrilateral", "box", "locate" }
)]
[AlgorithmInfo(
    Name = "直角约束轮廓矩形检测",
    CoreApi = "OpenCvSharp.Canny + FindContours + ApproxPolyDP + CornerSubPix + 内角直角容差校验 + MinAreaRect",
    ImplementationStrategy = "在 Canny 与闭运算闭合边缘上提取外轮廓，筛选面积与凸四顶点逼近轮廓，执行 CornerSubPix 亚像素角点细化并校验四个内角相对 90° 的偏差不超过 AngleTolerance，最后拟合最小外接旋转矩形并规范化长短边与 [-90°, 90°) 主方向角。",
    TimeComplexity = "O(W*H + C*P + R)，其中 W*H 为图像像素数，C*P 为轮廓点数，R 为检出矩形角点细化开销",
    TypicalLatency = "通常 1~8 ms（取决于图像尺寸与外轮廓数量）",
    SpaceComplexity = "O(W*H + C)（边缘中间图与外轮廓集合）",
    SuitableUseCases = new[]
    {
        "盒体、芯片封装、极片、PCB 板框等近似直角矩形工件的位置、长短边与旋转角检测。",
        "同视野多个矩形目标同时检出并按面积降序获取结构化 Rectangles 列表。"
    },
    UnsuitableUseCases = new[]
    {
        "严重透视倾斜导致四角偏离 90° 超过 AngleTolerance 的梯形目标（应改用四边形查找算子）。",
        "倒圆角较大或边缘局部缺损导致外轮廓不闭合、多边形顶点数不等于 4 的工件。"
    },
    KnownLimitations = new[]
    {
        "仅检索外部轮廓（RetrievalModes.External），嵌套内框不参与检测；内部 Canny 阈值固定为 60/180。",
        "标量端口 Center、Angle、Width、Height、NormalizedAngle、LongSide、ShortSide 仅对应面积最大的首个矩形。",
        "原始 Angle/Width/Height 直接遵循 OpenCvSharp MinAreaRect 约定，跨象限旋转建议优先使用 NormalizedAngle 与 LongSide/ShortSide。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测矩形目标的输入图像，支持灰度图或彩色图。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了所有检出矩形绿色边框与红色中心圆点的可视化图像。")]
[OutputPort("Rectangles", "矩形列表", PortDataType.Any, Description = "按面积降序排列的矩形字典列表，每项包含 CenterX/Y、Width/Height、Angle、NormalizedAngle、LongSide、ShortSide、Area 与 Points。")]
[OutputPort("Count", "矩形数量", PortDataType.Integer, Description = "通过面积、凸四顶点与直角容差校验的有效矩形总数量。")]
[OutputPort("Center", "中心坐标", PortDataType.Point, Description = "面积最大主矩形的中心像素坐标 Position(X, Y)；未检出时为 (0, 0)。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "面积最大主矩形由 OpenCvSharp MinAreaRect 输出的原始旋转角（单位：°）；未检出时为 0。")]
[OutputPort("Width", "Width", PortDataType.Float, Description = "面积最大主矩形由 MinAreaRect 输出的原始宽度（单位：px）；未检出时为 0。")]
[OutputPort("Height", "Height", PortDataType.Float, Description = "面积最大主矩形由 MinAreaRect 输出的原始高度（单位：px）；未检出时为 0。")]
[OutputPort("NormalizedAngle", "规范化角度", PortDataType.Float, Description = "面积最大主矩形沿长边方向折算至 [-90°, 90°) 区间的规范化旋转角度（单位：°）。")]
[OutputPort("LongSide", "长边长度", PortDataType.Float, Description = "面积最大主矩形的长边像素长度（单位：px）；未检出时为 0。")]
[OutputPort("ShortSide", "短边长度", PortDataType.Float, Description = "面积最大主矩形的短边像素长度（单位：px）；未检出时为 0。")]
[OperatorParam("MinArea", "Min Area", "int", DefaultValue = 100, Min = 0, Max = 100000000, Description = "候选轮廓参与矩形筛选所需的最小像素面积下限（单位：px²，须不大于 MaxArea）。")]
[OperatorParam("MaxArea", "Max Area", "int", DefaultValue = 10000000, Min = 0, Max = 100000000, Description = "候选轮廓允许的最大像素面积上限（单位：px²，须大于 0 且不小于 MinArea）。")]
[OperatorParam("AngleTolerance", "Angle Tolerance", "double", DefaultValue = 15.0, Min = 0.0, Max = 90.0, Description = "四边形每个内角相对于标准直角 90° 允许的最大角度偏差容差（0.0~90.0°）。")]
[OperatorParam("ApproxEpsilon", "Approx Epsilon", "double", DefaultValue = 0.02, Min = 0.0001, Max = 1000.0, Description = "轮廓多边形逼近容差：<= 1.0 时为轮廓周长的比例系数，> 1.0 时为绝对像素距离（px）。")]
public class RectangleDetectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RectangleDetection;

    public RectangleDetectionOperator(ILogger<RectangleDetectionOperator> logger) : base(logger)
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

        var minArea = GetIntParam(@operator, "MinArea", 100, 0, 100_000_000);
        var maxArea = GetIntParam(@operator, "MaxArea", 10_000_000, 0, 100_000_000);
        var angleTolerance = GetDoubleParam(@operator, "AngleTolerance", 15.0, 0.0, 90.0);
        var approxEpsilon = GetDoubleParam(@operator, "ApproxEpsilon", 0.02, 0.0001, 1000.0);

        using var gray = new Mat();
        if (src.Channels() == 1)
        {
            src.CopyTo(gray);
        }
        else
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }

        using var blurred = new Mat();
        Cv2.GaussianBlur(gray, blurred, new Size(5, 5), 0);
        using var edges = new Mat();
        Cv2.Canny(blurred, edges, 60, 180);
        using var closed = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(edges, closed, MorphTypes.Close, kernel);
        Cv2.FindContours(closed, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        var rectangles = new List<RectangleResult>();
        foreach (var contour in contours)
        {
            var area = Cv2.ContourArea(contour);
            if (area < minArea || area > maxArea)
            {
                continue;
            }

            var perimeter = Cv2.ArcLength(contour, true);
            var epsilon = approxEpsilon <= 1.0 ? perimeter * approxEpsilon : approxEpsilon;
            var approx = Cv2.ApproxPolyDP(contour, epsilon, true);
            if (approx.Length != 4 || !Cv2.IsContourConvex(approx))
            {
                continue;
            }

            var refinedCorners = RefineCorners(gray, approx);
            if (!IsNearRightAngle(refinedCorners, angleTolerance))
            {
                continue;
            }

            var rect = Cv2.MinAreaRect(refinedCorners);
            var normalized = NormalizeRect(rect);
            rectangles.Add(new RectangleResult(rect, OrderVertices(refinedCorners), area, normalized.Angle, normalized.LongSide, normalized.ShortSide));
        }

        rectangles = rectangles.OrderByDescending(rectangle => rectangle.Area).ToList();
        var resultImage = src.Clone();
        foreach (var rectangle in rectangles)
        {
            var pts = rectangle.Points.Select(point => new Point((int)Math.Round(point.X), (int)Math.Round(point.Y))).ToArray();
            Cv2.Polylines(resultImage, new[] { pts }, true, new Scalar(0, 255, 0), 2);
            Cv2.Circle(resultImage, new Point((int)Math.Round(rectangle.Rect.Center.X), (int)Math.Round(rectangle.Rect.Center.Y)), 3, new Scalar(0, 0, 255), -1);
        }

        var payload = rectangles.Select(rectangle => new Dictionary<string, object>
        {
            { "CenterX", rectangle.Rect.Center.X },
            { "CenterY", rectangle.Rect.Center.Y },
            { "Width", rectangle.Rect.Size.Width },
            { "Height", rectangle.Rect.Size.Height },
            { "Angle", rectangle.Rect.Angle },
            { "NormalizedAngle", rectangle.NormalizedAngle },
            { "LongSide", rectangle.LongSide },
            { "ShortSide", rectangle.ShortSide },
            { "Area", rectangle.Area },
            { "Points", rectangle.Points.Select(point => new Dictionary<string, object> { { "X", point.X }, { "Y", point.Y } }).ToList() }
        }).ToList();

        var primary = rectangles.FirstOrDefault();
        var output = new Dictionary<string, object>
        {
            { "Rectangles", payload },
            { "Count", rectangles.Count },
            { "Center", primary != null ? new Position(primary.Rect.Center.X, primary.Rect.Center.Y) : new Position(0, 0) },
            { "Angle", primary?.Rect.Angle ?? 0f },
            { "Width", primary?.Rect.Size.Width ?? 0f },
            { "Height", primary?.Rect.Size.Height ?? 0f },
            { "NormalizedAngle", primary?.NormalizedAngle ?? 0.0 },
            { "LongSide", primary?.LongSide ?? 0.0 },
            { "ShortSide", primary?.ShortSide ?? 0.0 }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var minArea = GetIntParam(@operator, "MinArea", 100);
        var maxArea = GetIntParam(@operator, "MaxArea", 10_000_000);
        if (minArea < 0 || maxArea <= 0 || minArea > maxArea)
        {
            return ValidationResult.Invalid("Invalid MinArea/MaxArea range");
        }

        var angleTolerance = GetDoubleParam(@operator, "AngleTolerance", 15.0);
        if (angleTolerance < 0 || angleTolerance > 90)
        {
            return ValidationResult.Invalid("AngleTolerance must be in [0, 90]");
        }

        return ValidationResult.Valid();
    }

    private static Point2f[] RefineCorners(Mat gray, IReadOnlyList<Point> approx)
    {
        var corners = approx.Select(point => new Point2f(point.X, point.Y)).ToArray();
        if (corners.Length != 4)
        {
            return corners;
        }

        if (corners.Any(point => point.X < 1 || point.X >= gray.Cols - 1 || point.Y < 1 || point.Y >= gray.Rows - 1))
        {
            return corners;
        }

        Cv2.CornerSubPix(
            gray,
            corners,
            new Size(5, 5),
            new Size(-1, -1),
            new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 30, 0.01));
        return corners;
    }

    private static bool IsNearRightAngle(IReadOnlyList<Point2f> polygon, double toleranceDeg)
    {
        if (polygon.Count != 4)
        {
            return false;
        }

        for (var i = 0; i < 4; i++)
        {
            var p0 = polygon[(i + 3) % 4];
            var p1 = polygon[i];
            var p2 = polygon[(i + 1) % 4];

            var v1 = new Point2d(p0.X - p1.X, p0.Y - p1.Y);
            var v2 = new Point2d(p2.X - p1.X, p2.Y - p1.Y);
            var dot = v1.X * v2.X + v1.Y * v2.Y;
            var n1 = Math.Sqrt(v1.X * v1.X + v1.Y * v1.Y);
            var n2 = Math.Sqrt(v2.X * v2.X + v2.Y * v2.Y);
            if (n1 < 1e-9 || n2 < 1e-9)
            {
                return false;
            }

            var cos = Math.Clamp(dot / (n1 * n2), -1.0, 1.0);
            var angle = Math.Acos(cos) * 180.0 / Math.PI;
            if (Math.Abs(90.0 - angle) > toleranceDeg)
            {
                return false;
            }
        }

        return true;
    }

    private static Point2f[] OrderVertices(IEnumerable<Point2f> points)
    {
        var ordered = points.ToArray();
        if (ordered.Length != 4)
        {
            return ordered;
        }

        var centroidX = ordered.Average(point => point.X);
        var centroidY = ordered.Average(point => point.Y);
        ordered = ordered
            .Select(point => new { Point = point, Angle = Math.Atan2(point.Y - centroidY, point.X - centroidX) })
            .OrderBy(item => item.Angle)
            .Select(item => item.Point)
            .ToArray();

        if (SignedArea(ordered) < 0)
        {
            Array.Reverse(ordered);
        }

        var startIndex = Enumerable.Range(0, ordered.Length)
            .OrderBy(index => ordered[index].Y)
            .ThenBy(index => ordered[index].X)
            .First();

        return Enumerable.Range(0, ordered.Length)
            .Select(offset => ordered[(startIndex + offset) % ordered.Length])
            .ToArray();
    }

    private static (double Angle, double LongSide, double ShortSide) NormalizeRect(RotatedRect rect)
    {
        double width = rect.Size.Width;
        double height = rect.Size.Height;
        double angle = rect.Angle;

        if (height > width)
        {
            (width, height) = (height, width);
            angle += 90.0;
        }

        while (angle >= 90.0)
        {
            angle -= 180.0;
        }

        while (angle < -90.0)
        {
            angle += 180.0;
        }

        return (angle, width, height);
    }

    private static double SignedArea(IReadOnlyList<Point2f> polygon)
    {
        double area = 0;
        for (var index = 0; index < polygon.Count; index++)
        {
            var current = polygon[index];
            var next = polygon[(index + 1) % polygon.Count];
            area += (current.X * next.Y) - (next.X * current.Y);
        }

        return area * 0.5;
    }

    private sealed record RectangleResult(RotatedRect Rect, Point2f[] Points, double Area, double NormalizedAngle, double LongSide, double ShortSide);
}
