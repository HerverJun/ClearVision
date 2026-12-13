// QuadrilateralFindOperator.cs
// 四边形查找算子
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "四边形查找",
    Description = "查找不受直角约束的四边形轮廓。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "quadrilateral",
    Keywords = new[] { "quadrilateral", "polygon", "trapezoid" }
)]
[AlgorithmInfo(
    Name = "多边形逼近与亚像素角点四边形检测",
    CoreApi = "OpenCvSharp 高斯平滑 + Canny 边缘 + MorphologyEx(Close) 闭运算 + FindContours + ApproxPolyDP + CornerSubPix",
    ImplementationStrategy = "对灰度图像执行高斯平滑、Canny 边缘提取与 3x3 闭运算后检索外部轮廓，按面积筛选并用道格拉斯-普克（ApproxPolyDP）多边形逼近过滤出 4 顶点轮廓（可选凸性校验），经 CornerSubPix 亚像素角点精修与极角顺时针规范化排序后按面积降序输出。",
    TimeComplexity = "O(W*H + C*P + Q*R)，其中 W*H 为图像像素数，C*P 为轮廓点数，Q 为检出四边形数，R 为 CornerSubPix 局部迭代开销",
    TypicalLatency = "通常 1~8 ms（取决于图像分辨率与候选外轮廓数量）",
    SpaceComplexity = "O(W*H + C)（边缘中间图与外轮廓缓存）",
    SuitableUseCases = new[]
    {
        "发生透视梯形畸变的平面卡片、标签、屏幕边框或非直角菱形/梯形工件轮廓定位。",
        "为下游透视变换（WarpPerspective）提供按一致拓扑顺序排列的 4 个亚像素角点。"
    },
    UnsuitableUseCases = new[]
    {
        "圆角过大导致四顶点多边形逼近退化为多于 4 个顶点的目标。",
        "边缘严重断裂、被遮挡无法闭合为单一外轮廓的四边形（闭运算核为固定 3x3）。"
    },
    KnownLimitations = new[]
    {
        "仅检索最外层轮廓（RetrievalModes.External），嵌套在封闭外框内部的孔洞四边形不会被检出。",
        "Vertices、OrderedVertices、Area 与 Center 仅输出面积最大的主四边形结果，其余四边形仅绘制在结果图像并计入 Count。",
        "紧贴图像最外圈 1 像素边界的角点会跳过 CornerSubPix 亚像素细化。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测四边形轮廓的输入图像，支持灰度图或彩色图。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "在原图副本上以绿色闭合多边形绘制所有检出四边形轮廓的可视化图像。")]
[OutputPort("Vertices", "顶点列表", PortDataType.PointList, Description = "面积最大四边形经亚像素细化后的原始 4 顶点坐标列表（List<Position>）；未检出时为空列表。")]
[OutputPort("OrderedVertices", "有序顶点列表", PortDataType.PointList, Description = "面积最大四边形以最上方（Y 最小、次选 X 最小）角点起始、按正向环绕排列的 4 顶点列表。")]
[OutputPort("Count", "检出数量", PortDataType.Integer, Description = "满足面积、四顶点逼近及可选凸性约束的四边形总数量。")]
[OutputPort("Area", "Area", PortDataType.Float, Description = "面积最大主四边形的轮廓包围面积（单位：px²）；未检出时为 0。")]
[OutputPort("Center", "质心坐标", PortDataType.Point, Description = "由几何矩计算的面积最大主四边形质心像素坐标 Position(X, Y)；未检出时为 (0, 0)。")]
[OperatorParam("MinArea", "Min Area", "int", DefaultValue = 100, Min = 0, Max = 100000000, Description = "候选轮廓参与四边形逼近所需的最小像素面积下限（单位：px²，须不大于 MaxArea）。")]
[OperatorParam("MaxArea", "Max Area", "int", DefaultValue = 10000000, Min = 0, Max = 100000000, Description = "候选轮廓允许的最大像素面积上限（单位：px²，须大于 0 且不小于 MinArea）。")]
[OperatorParam("ApproxEpsilon", "Approx Epsilon", "double", DefaultValue = 0.02, Min = 0.0001, Max = 1000.0, Description = "多边形逼近精度阈值：<= 1.0 时表示占轮廓周长的比例系数，> 1.0 时表示绝对像素距离（px）。")]
[OperatorParam("ConvexOnly", "Convex Only", "bool", DefaultValue = false, Description = "是否仅保留几何凸四边形（开启后会自动剔除凹四边形或自交退化轮廓）。")]
public class QuadrilateralFindOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.QuadrilateralFind;

    public QuadrilateralFindOperator(ILogger<QuadrilateralFindOperator> logger) : base(logger)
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
        var approxEpsilon = GetDoubleParam(@operator, "ApproxEpsilon", 0.02, 0.0001, 1000.0);
        var convexOnly = GetBoolParam(@operator, "ConvexOnly", false);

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
        using var edge = new Mat();
        Cv2.Canny(blurred, edge, 60, 180);
        using var closed = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(edge, closed, MorphTypes.Close, kernel);
        Cv2.FindContours(closed, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        var quads = new List<(Point2f[] Points, Point2f[] OrderedPoints, double Area, Position Center)>();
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
            if (approx.Length != 4)
            {
                continue;
            }

            if (convexOnly && !Cv2.IsContourConvex(approx))
            {
                continue;
            }

            var refinedCorners = RefineCorners(gray, approx);
            var moments = Cv2.Moments(refinedCorners);
            var center = moments.M00 > 1e-9
                ? new Position(moments.M10 / moments.M00, moments.M01 / moments.M00)
                : new Position(0, 0);

            quads.Add((refinedCorners, OrderVertices(refinedCorners), area, center));
        }

        quads = quads.OrderByDescending(quad => quad.Area).ToList();
        var primary = quads.FirstOrDefault();

        var resultImage = src.Clone();
        foreach (var quad in quads)
        {
            var drawPoints = quad.OrderedPoints
                .Select(point => new Point((int)Math.Round(point.X), (int)Math.Round(point.Y)))
                .ToArray();
            Cv2.Polylines(resultImage, new[] { drawPoints }, true, new Scalar(0, 255, 0), 2);
        }

        var vertices = primary.Points == null ? new List<Position>() : primary.Points.Select(point => new Position(point.X, point.Y)).ToList();
        var orderedVertices = primary.OrderedPoints == null ? new List<Position>() : primary.OrderedPoints.Select(point => new Position(point.X, point.Y)).ToList();

        var output = new Dictionary<string, object>
        {
            { "Vertices", vertices },
            { "OrderedVertices", orderedVertices },
            { "Count", quads.Count },
            { "Area", primary.Area },
            { "Center", primary.Center ?? new Position(0, 0) }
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

    private static Point2f[] OrderVertices(Point2f[] points)
    {
        if (points.Length != 4)
        {
            return points;
        }

        var centroidX = points.Average(point => point.X);
        var centroidY = points.Average(point => point.Y);
        var ordered = points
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
}
