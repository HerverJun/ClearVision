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
    Keywords = new[] { "quadrilateral", "polygon", "trapezoid" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多边形逼近与亚像素角点四边形检测",
    CoreApi = "QuadrilateralFindCore + OperatorImageDepthHelper + OpenCvSharp 高斯平滑 + Canny 边缘 + MorphologyEx(Close) 闭运算 + FindContours + ApproxPolyDP + CornerSubPix",
    ImplementationStrategy = "将 CV_8U/CV_16U/CV_32F（1/3/4 通道）输入统一转换并仿射量化至 8 位单通道灰度工作域，执行高斯平滑、Canny 边缘提取与 3x3 闭运算后检索外部轮廓，按面积筛选并用 ApproxPolyDP 多边形逼近过滤出 4 顶点轮廓；先校验简单/严格凸四边形拓扑（剔除自交蝴蝶结与共线退化顶点），再以边界与邻点间距自适应安全窗口执行 CornerSubPix 亚像素角点精修（精修越界或拓扑退化时安全回退至精修前整数角点），保持简单周界顺时针环绕并以顶部最小 Y 亚像素容差带内最小 X 顶点（TL->TR->BR->BL）确定性对齐起点，按面积降序输出。",
    TimeComplexity = "O(W*H + C*P + Q*R)，其中 W*H 为图像像素数，C*P 为轮廓点数，Q 为检出四边形数，R 为 CornerSubPix 局部迭代开销",
    TypicalLatency = "通常 1~8 ms（取决于图像分辨率与候选外轮廓数量）",
    SpaceComplexity = "O(W*H + C)（8 位灰度工作图、边缘中间图、外轮廓缓存与 CV_8UC3 可视化底图）",
    SuitableUseCases = new[]
    {
        "发生透视梯形畸变的平面卡片、标签、屏幕边框或非直角菱形/梯形/合法凹四边形工件轮廓定位。",
        "为下游透视变换（WarpPerspective）提供按一致顺时针拓扑顺序（TL->TR->BR->BL）排列的 4 个亚像素角点。"
    },
    UnsuitableUseCases = new[]
    {
        "圆角过大导致四顶点多边形逼近退化为多于 4 个顶点的目标。",
        "边缘严重断裂、被遮挡无法闭合为单一外轮廓的四边形（闭运算核为固定 3x3）。"
    },
    KnownLimitations = new[]
    {
        "仅检索最外层轮廓（RetrievalModes.External），嵌套在封闭外框内部的孔洞四边形不会被检出；16U/32F 图像先按每帧有效灰度范围仿射量化至 8 位后以固定 Canny 阈值 60/180 提取边缘。",
        "Vertices、OrderedVertices、Area 与 Center 仅输出面积最大的主四边形结果，其余四边形仅绘制在结果图像并计入 Count。",
        "紧贴图像最外圈边界或邻点间距过小的角点会自动收缩或跳过 CornerSubPix 亚像素窗口，精修破坏简单/凸四边形拓扑时自动回退精修前整数角点。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(QuadrilateralFindImageContractProvider))]
[OperatorGenerationDependency(typeof(QuadrilateralFindCore))]
[OperatorGenerationDependency(typeof(QuadrilateralFindImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测四边形轮廓的输入图像，支持 CV_8U/CV_16U/CV_32F 位深的 1/3/4 通道图像。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "在 CV_8UC3 可视化画布上以绿色闭合多边形绘制所有检出四边形轮廓的结果图像。")]
[OutputPort("Vertices", "顶点列表", PortDataType.PointList, Description = "面积最大四边形经亚像素细化（或安全回退）后的原始 4 顶点坐标列表（List<Position>）；未检出时为空列表。")]
[OutputPort("OrderedVertices", "有序顶点列表", PortDataType.PointList, Description = "面积最大四边形保持简单周界顺时针环绕（TL->TR->BR->BL）、以顶部最小 Y 容差带内最小 X 角点起始的确定性 4 顶点列表。")]
[OutputPort("Count", "检出数量", PortDataType.Integer, Description = "满足面积、四顶点逼近及简单/凸四边形几何拓扑约束的四边形总数量。")]
[OutputPort("Area", "Area", PortDataType.Float, Description = "面积最大主四边形的轮廓包围面积（单位：px²）；未检出时为 0。")]
[OutputPort("Center", "质心坐标", PortDataType.Point, Description = "由面积分块几何矩计算的面积最大主四边形质心像素坐标 Position(X, Y)；未检出时为 (0, 0)。")]
[OperatorParam("MinArea", "Min Area", "int", DefaultValue = 100, Min = 0, Max = 100000000, Description = "候选轮廓参与四边形逼近所需的最小像素面积下限（单位：px²，须不大于 MaxArea）。")]
[OperatorParam("MaxArea", "Max Area", "int", DefaultValue = 10000000, Min = 0, Max = 100000000, Description = "候选轮廓允许的最大像素面积上限（单位：px²，须大于 0 且不小于 MinArea）。")]
[OperatorParam("ApproxEpsilon", "Approx Epsilon", "double", DefaultValue = 0.02, Min = 0.0001, Max = 1000.0, Description = "多边形逼近精度阈值：<= 1.0 时表示占轮廓周长的比例系数，> 1.0 时表示绝对像素距离（px）。")]
[OperatorParam("ConvexOnly", "Convex Only", "bool", DefaultValue = false, Description = "是否仅保留严格几何凸四边形（关闭时允许合法简单凹四边形，但始终剔除自交蝴蝶结与共线退化轮廓）。")]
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

        if (!QuadrilateralFindCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var depth = src.Depth();
        var depthName = ToDepthName(depth);
        var hasNonFiniteFloat = depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true);
        if (!QuadrilateralFindCore.TryValidateImageLayout(depthName, src.Channels(), hasNonFiniteFloat, out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        using var grayNative = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        using var gray8u = OperatorImageDepthHelper.ConvertSingleChannelToByte(grayNative, out _, out _);

        using var blurred = new Mat();
        Cv2.GaussianBlur(gray8u, blurred, new Size(5, 5), 0);
        using var edge = new Mat();
        Cv2.Canny(blurred, edge, 60, 180);
        using var closed = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(edge, closed, MorphTypes.Close, kernel);
        Cv2.FindContours(closed, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        var quads = new List<QuadrilateralCandidate>();
        foreach (var contour in contours)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var area = Cv2.ContourArea(contour);
            if (!QuadrilateralFindCore.IsAreaInRange(area, parameters.MinArea, parameters.MaxArea))
            {
                continue;
            }

            var perimeter = Cv2.ArcLength(contour, true);
            if (!QuadrilateralFindCore.TryComputeApproxEpsilon(perimeter, parameters.ApproxEpsilon, out var epsilon))
            {
                continue;
            }

            var approx = Cv2.ApproxPolyDP(contour, epsilon, true);
            if (approx.Length != 4)
            {
                continue;
            }

            var approxVertices = new QuadrilateralVertex2D[4];
            for (var i = 0; i < 4; i++)
            {
                approxVertices[i] = new QuadrilateralVertex2D(approx[i].X, approx[i].Y);
            }

            if (!QuadrilateralFindCore.TryValidateAndOrderQuadrilateral(
                    approxVertices,
                    parameters.ConvexOnly,
                    out _,
                    out _,
                    out _))
            {
                continue;
            }

            var (refinedVertices, maxAppliedHalfWin) = TryRefineCornersSafely(gray8u, approxVertices);
            if (!QuadrilateralFindCore.TryResolveRefinedOrFallbackQuadrilateral(
                    approxVertices,
                    refinedVertices,
                    parameters.ConvexOnly,
                    gray8u.Cols,
                    gray8u.Rows,
                    maxAppliedHalfWin,
                    out var validated))
            {
                continue;
            }

            var center = new Position(validated.Centroid.X, validated.Centroid.Y);
            quads.Add(new QuadrilateralCandidate(
                validated.Vertices,
                validated.OrderedVertices,
                area,
                center));
        }

        quads = quads
            .OrderByDescending(quad => quad.Area)
            .ThenBy(quad => quad.Center.Y)
            .ThenBy(quad => quad.Center.X)
            .ToList();

        var primary = quads.FirstOrDefault();

        Mat? resultImage = null;
        try
        {
            resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
            foreach (var quad in quads)
            {
                DrawQuadrilateralSafely(resultImage, quad.OrderedVertices);
            }

            var vertices = primary is null
                ? new List<Position>()
                : primary.Vertices.Select(point => new Position(point.X, point.Y)).ToList();
            var orderedVertices = primary is null
                ? new List<Position>()
                : primary.OrderedVertices.Select(point => new Position(point.X, point.Y)).ToList();

            var output = new Dictionary<string, object>
            {
                { "Vertices", vertices },
                { "OrderedVertices", orderedVertices },
                { "Count", quads.Count },
                { "Area", primary?.Area ?? 0.0 },
                { "Center", primary?.Center ?? new Position(0, 0) }
            };

            var imageOutput = CreateImageOutput(resultImage, output);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        QuadrilateralFindCore.ValidateParameters(@operator);

    private static (QuadrilateralVertex2D[]? RefinedVertices, int MaxAppliedHalfWin) TryRefineCornersSafely(
        Mat gray8u,
        QuadrilateralVertex2D[] approxVertices)
    {
        if (approxVertices.Length != 4 || gray8u.Cols < 5 || gray8u.Rows < 5)
        {
            return (null, 0);
        }

        var refined = new QuadrilateralVertex2D[4];
        var anyRefined = false;
        var maxAppliedHalfWin = 0;
        var singleCorner = new Point2f[1];
        var criteria = new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 30, 0.01);

        for (var i = 0; i < 4; i++)
        {
            if (!QuadrilateralFindCore.TryComputeSafeCornerSubPixHalfWin(
                    approxVertices,
                    i,
                    gray8u.Cols,
                    gray8u.Rows,
                    out var safeHalfWin))
            {
                refined[i] = approxVertices[i];
                continue;
            }

            singleCorner[0] = new Point2f((float)approxVertices[i].X, (float)approxVertices[i].Y);
            var refinedSingle = Cv2.CornerSubPix(
                gray8u,
                singleCorner,
                new Size(safeHalfWin, safeHalfWin),
                new Size(-1, -1),
                criteria);

            var refinedPt = refinedSingle is { Length: > 0 } ? refinedSingle[0] : singleCorner[0];
            var candidate = new QuadrilateralVertex2D(refinedPt.X, refinedPt.Y);
            if (QuadrilateralFindCore.IsRefinedCornerWithinBoundsAndDrift(
                    approxVertices[i],
                    candidate,
                    gray8u.Cols,
                    gray8u.Rows,
                    safeHalfWin))
            {
                refined[i] = candidate;
                anyRefined = true;
                if (safeHalfWin > maxAppliedHalfWin)
                {
                    maxAppliedHalfWin = safeHalfWin;
                }
            }
            else
            {
                refined[i] = approxVertices[i];
            }
        }

        return anyRefined ? (refined, maxAppliedHalfWin) : (null, 0);
    }

    private static void DrawQuadrilateralSafely(
        Mat canvas,
        IReadOnlyList<QuadrilateralVertex2D> orderedVertices)
    {
        if (orderedVertices.Count != 4 || canvas.Cols <= 0 || canvas.Rows <= 0)
        {
            return;
        }

        var color = new Scalar(0, 255, 0);
        if (QuadrilateralFindCore.AreAllVerticesWithinSafeDrawRange(orderedVertices))
        {
            var drawPoints = new Point[4];
            for (var i = 0; i < 4; i++)
            {
                drawPoints[i] = new Point(
                    Math.Clamp((int)Math.Round(orderedVertices[i].X), -QuadrilateralFindCore.SafeDrawCoordinateLimit, QuadrilateralFindCore.SafeDrawCoordinateLimit),
                    Math.Clamp((int)Math.Round(orderedVertices[i].Y), -QuadrilateralFindCore.SafeDrawCoordinateLimit, QuadrilateralFindCore.SafeDrawCoordinateLimit));
            }

            Cv2.Polylines(canvas, new[] { drawPoints }, true, color, 2);
            return;
        }

        var maxX = canvas.Cols - 1;
        var maxY = canvas.Rows - 1;
        for (var i = 0; i < 4; i++)
        {
            var curr = orderedVertices[i];
            var next = orderedVertices[(i + 1) % 4];
            if (QuadrilateralFindCore.TryClipSegmentToBounds(
                    curr.X,
                    curr.Y,
                    next.X,
                    next.Y,
                    0,
                    0,
                    maxX,
                    maxY,
                    out var seg))
            {
                Cv2.Line(canvas, new Point(seg.X0, seg.Y0), new Point(seg.X1, seg.Y1), color, 2);
            }
        }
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

    private sealed record QuadrilateralCandidate(
        QuadrilateralVertex2D[] Vertices,
        QuadrilateralVertex2D[] OrderedVertices,
        double Area,
        Position Center);
}
