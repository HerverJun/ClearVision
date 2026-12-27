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
    Keywords = new[] { "rectangle", "quadrilateral", "box", "locate" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "直角约束轮廓矩形检测",
    CoreApi = "RectangleDetectionCore + OperatorImageDepthHelper + OpenCvSharp.Canny + FindContours + ApproxPolyDP + CornerSubPix + MinAreaRect",
    ImplementationStrategy = "将 CV_8U/CV_16U/CV_32F（1/3/4 通道）输入统一转换并仿射量化至 8 位单通道灰度工作域，在 Canny 与闭运算闭合边缘上提取外轮廓，筛选面积与凸四顶点逼近轮廓，执行 CornerSubPix 亚像素角点细化后复验严格同向凸四边形、边长下界与四个内角相对 90° 的偏差容差，最后拟合最小外接旋转矩形并对长方形（[-90°, 90°)）与近正方形（[-45°, 45°)）连续确定性折算主方向角。",
    TimeComplexity = "O(W*H + C*P + R)，其中 W*H 为图像像素数，C*P 为轮廓点数，R 为检出矩形角点细化开销",
    TypicalLatency = "通常 1~8 ms（取决于图像尺寸与外轮廓数量）",
    SpaceComplexity = "O(W*H + C)（8 位灰度工作图、边缘中间图、外轮廓集合与 CV_8UC3 可视化底图）",
    SuitableUseCases = new[]
    {
        "盒体、芯片封装、极片、PCB 板框等近似直角矩形或正方形工件的位置、长短边与旋转角检测。",
        "同视野多个矩形目标同时检出并按面积降序获取结构化 Rectangles 列表。"
    },
    UnsuitableUseCases = new[]
    {
        "严重透视倾斜导致四角偏离 90° 超过 AngleTolerance 的梯形目标（应改用四边形查找算子）。",
        "倒圆角较大或边缘局部缺损导致外轮廓不闭合、多边形顶点数不等于 4 的工件。"
    },
    KnownLimitations = new[]
    {
        "仅检索外部轮廓（RetrievalModes.External），嵌套内框不参与检测；16U/32F 图像先按每帧有效灰度范围仿射量化至 8 位后以固定 Canny 阈值 60/180 提取边缘。",
        "标量端口 Center、Angle、Width、Height、NormalizedAngle、LongSide、ShortSide 仅对应面积最大的首个矩形。",
        "长方形 NormalizedAngle 沿长边折算至 [-90°, 90°)，近正方形（长短边相对差 <= 1e-4）利用 90° 旋转对称性连续折算至 [-45°, 45°) 以消除宽高翻转跳变。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(RectangleDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(RectangleDetectionCore))]
[OperatorGenerationDependency(typeof(RectangleDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测矩形目标的输入图像，支持 CV_8U/CV_16U/CV_32F 位深的 1/3/4 通道图像。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了所有检出矩形绿色边框与红色中心圆点的 CV_8UC3 可视化图像。")]
[OutputPort("Rectangles", "矩形列表", PortDataType.Any, Description = "按面积降序排列的矩形字典列表，每项包含 CenterX/Y、Width/Height、Angle、NormalizedAngle、LongSide、ShortSide、Area 与 Points。")]
[OutputPort("Count", "矩形数量", PortDataType.Integer, Description = "通过面积、严格凸四顶点与直角容差校验的有效矩形总数量。")]
[OutputPort("Center", "中心坐标", PortDataType.Point, Description = "面积最大主矩形的中心像素坐标 Position(X, Y)；未检出时为 (0, 0)。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "面积最大主矩形由 OpenCvSharp MinAreaRect 输出的原始旋转角（单位：°）；未检出时为 0。")]
[OutputPort("Width", "Width", PortDataType.Float, Description = "面积最大主矩形由 MinAreaRect 输出的原始宽度（单位：px）；未检出时为 0。")]
[OutputPort("Height", "Height", PortDataType.Float, Description = "面积最大主矩形由 MinAreaRect 输出的原始高度（单位：px）；未检出时为 0。")]
[OutputPort("NormalizedAngle", "规范化角度", PortDataType.Float, Description = "面积最大主矩形折算至 [-90°, 90°)（近正方形折算至 [-45°, 45°)）的连续规范化旋转角度（单位：°）。")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        if (!RectangleDetectionCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var depth = src.Depth();
        var depthName = ToDepthName(depth);
        var hasNonFiniteFloat = depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true);
        if (!RectangleDetectionCore.TryValidateImageLayout(depthName, src.Channels(), hasNonFiniteFloat, out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        using var grayNative = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        using var gray8u = OperatorImageDepthHelper.ConvertSingleChannelToByte(grayNative, out _, out _);

        using var blurred = new Mat();
        Cv2.GaussianBlur(gray8u, blurred, new Size(5, 5), 0);
        using var edges = new Mat();
        Cv2.Canny(blurred, edges, 60, 180);
        using var closed = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(edges, closed, MorphTypes.Close, kernel);
        Cv2.FindContours(closed, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        var rectangles = new List<RectangleResult>();
        foreach (var contour in contours)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var area = Cv2.ContourArea(contour);
            if (!RectangleDetectionCore.IsAreaInRange(area, parameters.MinArea, parameters.MaxArea))
            {
                continue;
            }

            var perimeter = Cv2.ArcLength(contour, true);
            if (!double.IsFinite(perimeter) || perimeter <= 0.0)
            {
                continue;
            }

            var epsilon = RectangleDetectionCore.ComputeApproxEpsilon(perimeter, parameters.ApproxEpsilon);
            var approx = Cv2.ApproxPolyDP(contour, epsilon, true);
            if (approx.Length != 4 || !Cv2.IsContourConvex(approx))
            {
                continue;
            }

            var approxVertices = new RectangleVertex2D[4];
            for (var i = 0; i < 4; i++)
            {
                approxVertices[i] = new RectangleVertex2D(approx[i].X, approx[i].Y);
            }

            var approxSignedArea = RectangleDetectionCore.ComputeSignedArea(approxVertices);
            if (!double.IsFinite(approxSignedArea) || Math.Abs(approxSignedArea) < RectangleDetectionCore.MinPolygonAreaPx2)
            {
                continue;
            }

            var refinedCorners = RefineCorners(gray8u, approx);
            var refinedValid =
                refinedCorners.Length == 4 &&
                !refinedCorners.Any(point =>
                    !float.IsFinite(point.X) ||
                    !float.IsFinite(point.Y) ||
                    point.X < -0.5f ||
                    point.X > gray8u.Cols - 0.5f ||
                    point.Y < -0.5f ||
                    point.Y > gray8u.Rows - 0.5f);

            RectangleVertex2D[]? orderedVertices = null;
            if (refinedValid)
            {
                var refinedVertices = new RectangleVertex2D[4];
                for (var i = 0; i < 4; i++)
                {
                    refinedVertices[i] = new RectangleVertex2D(refinedCorners[i].X, refinedCorners[i].Y);
                }

                var refinedSignedArea = RectangleDetectionCore.ComputeSignedArea(refinedVertices);
                if (double.IsFinite(refinedSignedArea) &&
                    (approxSignedArea * refinedSignedArea) > 0.0 &&
                    RectangleDetectionCore.TryValidateAndOrderQuadrilateral(
                        refinedVertices,
                        parameters.AngleTolerance,
                        out var candidateOrdered,
                        out _))
                {
                    orderedVertices = candidateOrdered;
                }
            }

            if (orderedVertices == null &&
                !RectangleDetectionCore.TryValidateAndOrderQuadrilateral(
                    approxVertices,
                    parameters.AngleTolerance,
                    out orderedVertices,
                    out _))
            {
                continue;
            }

            var orderedPoints = new Point2f[4];
            for (var i = 0; i < 4; i++)
            {
                orderedPoints[i] = new Point2f((float)orderedVertices[i].X, (float)orderedVertices[i].Y);
            }

            var rect = Cv2.MinAreaRect(orderedPoints);
            if (!float.IsFinite(rect.Center.X) ||
                !float.IsFinite(rect.Center.Y) ||
                !float.IsFinite(rect.Size.Width) ||
                !float.IsFinite(rect.Size.Height) ||
                !float.IsFinite(rect.Angle))
            {
                continue;
            }

            var normalized = RectangleDetectionCore.NormalizeRotatedRectangle(
                rect.Size.Width,
                rect.Size.Height,
                rect.Angle);
            rectangles.Add(new RectangleResult(
                rect,
                orderedPoints,
                area,
                normalized.NormalizedAngle,
                normalized.LongSide,
                normalized.ShortSide));
        }

        rectangles = rectangles
            .OrderByDescending(rectangle => rectangle.Area)
            .ThenBy(rectangle => rectangle.Rect.Center.Y)
            .ThenBy(rectangle => rectangle.Rect.Center.X)
            .ToList();

        Mat? resultImage = null;
        try
        {
            resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
            foreach (var rectangle in rectangles)
            {
                const int safeDrawLimit = 16_384;
                if (rectangle.Points.All(point =>
                        Math.Abs(point.X) <= safeDrawLimit && Math.Abs(point.Y) <= safeDrawLimit))
                {
                    var pts = rectangle.Points
                        .Select(point => new Point(
                            Math.Clamp((int)Math.Round(point.X), -safeDrawLimit, safeDrawLimit),
                            Math.Clamp((int)Math.Round(point.Y), -safeDrawLimit, safeDrawLimit)))
                        .ToArray();
                    Cv2.Polylines(resultImage, new[] { pts }, true, new Scalar(0, 255, 0), 2);
                }

                if (Math.Abs(rectangle.Rect.Center.X) <= safeDrawLimit &&
                    Math.Abs(rectangle.Rect.Center.Y) <= safeDrawLimit)
                {
                    Cv2.Circle(
                        resultImage,
                        new Point(
                            Math.Clamp((int)Math.Round(rectangle.Rect.Center.X), -safeDrawLimit, safeDrawLimit),
                            Math.Clamp((int)Math.Round(rectangle.Rect.Center.Y), -safeDrawLimit, safeDrawLimit)),
                        3,
                        new Scalar(0, 0, 255),
                        -1);
                }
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

            var imageOutput = CreateImageOutput(resultImage, "ImageWidth", "ImageHeight", output);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        RectangleDetectionCore.ValidateParameters(@operator);

    private static Point2f[] RefineCorners(Mat gray8u, IReadOnlyList<Point> approx)
    {
        var corners = approx.Select(point => new Point2f(point.X, point.Y)).ToArray();
        if (corners.Length != 4 || gray8u.Cols <= 2 || gray8u.Rows <= 2)
        {
            return corners;
        }

        var minMargin = int.MaxValue;
        for (var i = 0; i < corners.Length; i++)
        {
            var pt = corners[i];
            var marginX = Math.Min((int)Math.Floor(pt.X), (gray8u.Cols - 1) - (int)Math.Ceiling(pt.X));
            var marginY = Math.Min((int)Math.Floor(pt.Y), (gray8u.Rows - 1) - (int)Math.Ceiling(pt.Y));
            minMargin = Math.Min(minMargin, Math.Min(marginX, marginY));
        }

        if (minMargin < 1)
        {
            return corners;
        }

        var winHalf = Math.Min(5, minMargin);
        Cv2.CornerSubPix(
            gray8u,
            corners,
            new Size(winHalf, winHalf),
            new Size(-1, -1),
            new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 30, 0.01));
        return corners;
    }

    private static string ToDepthName(MatType depth)
    {
        if (depth == MatType.CV_8U) return "CV_8U";
        if (depth == MatType.CV_8S) return "CV_8S";
        if (depth == MatType.CV_16U) return "CV_16U";
        if (depth == MatType.CV_16S) return "CV_16S";
        if (depth == MatType.CV_32S) return "CV_32S";
        if (depth == MatType.CV_32F) return "CV_32F";
        if (depth == MatType.CV_64F) return "CV_64F";
        return depth.ToString();
    }

    private sealed record RectangleResult(
        RotatedRect Rect,
        Point2f[] Points,
        double Area,
        double NormalizedAngle,
        double LongSide,
        double ShortSide);
}
