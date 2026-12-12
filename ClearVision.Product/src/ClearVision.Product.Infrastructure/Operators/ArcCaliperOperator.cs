// ArcCaliperOperator.cs
// 圆弧卡尺算子 - 沿圆弧路径扫描边缘点
// 对标 Halcon: measure_pos on arc

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "圆弧卡尺",
    Description = "沿圆弧路径检测边缘，支持亚像素精度。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "arc-caliper",
    Keywords = new[] { "Caliper", "Arc", "Edge", "Measurement", "Circle" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "径向条带剖面圆弧边缘亚像素扫描",
    CoreApi = "圆弧角度采样 -> IndustrialCaliperKernel.SampleBandProfile -> EstimateEdgeThreshold -> DetectEdges -> InterpolatePosition, Cv2.CvtColor/Ellipse",
    ImplementationStrategy = "按 1° 固定角度步长沿给定圆弧生成径向法线扫描线（半长 ±6 px、条带平均厚度 5 px、采样数 33），调用 IndustrialCaliperKernel 提取径向灰度剖面并做高斯平滑与极性感知边缘检测，选取最强响应插值还原为图像亚像素坐标。",
    TimeComplexity = "O(A*S)（A 为圆弧角度采样步数，S 为单条径向剖面采样规模）",
    TypicalLatency = "31 个合成 Golden 基准用例实测平均 4.169 ms，最大 5.747 ms",
    SpaceComplexity = "O(W*H + S + P)（灰度/可视化图像缓冲、单剖面数组 S 及检出边缘点集 P）",
    SuitableUseCases = new[] { "圆心、半径及角度搜索跨度已由上游定位约束的圆弧或环形零件边缘点集亚像素采集。" },
    UnsuitableUseCases = new[] { "无先验圆心与半径估计的未知圆全局搜索（应改用圆测量算子）。", "低纹理弱对比度圆弧且下游要求对无边缘响应返回显式低置信度失败的场景。" },
    KnownLimitations = new[] { "当前角度扫描步长固定为 1°、径向搜索半长固定为 ±6 px，极短圆弧或大偏心目标建议改用圆测量 CaliperFitV2 模式。", "距图像边界 6 px 以内的采样点会被跳过；输出包含检出边缘点列表与数量，但尚未逐点暴露定位不确定度或显式无边缘失败状态码。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待沿圆弧路径扫描边缘的输入图像（支持单通道灰度图或三通道 BGR 图像）。")]
[InputPort("CenterX", "圆弧中心 X", PortDataType.Integer, IsRequired = true, Description = "圆弧扫描路径的圆心 X 像素坐标（px），未提供有效整数时回退取图像宽度中心。")]
[InputPort("CenterY", "圆弧中心 Y", PortDataType.Integer, IsRequired = true, Description = "圆弧扫描路径的圆心 Y 像素坐标（px），未提供有效整数时回退取图像高度中心。")]
[InputPort("Radius", "圆弧半径", PortDataType.Integer, IsRequired = true, Description = "圆弧扫描路径的标称半径（px，须大于 0），径向搜索区间为该半径内外 ±6 px。")]
[InputPort("StartAngle", "起始角度", PortDataType.Float, IsRequired = false, Description = "圆弧扫描起始角度（deg，默认 0°），内部自动归一化至 [0°, 360°)。")]
[InputPort("EndAngle", "终止角度", PortDataType.Float, IsRequired = false, Description = "圆弧扫描终止角度（deg，默认 360°），与起始角度构成正方向圆弧扫描跨度。")]
[InputPort("Transition", "极性过渡", PortDataType.String, IsRequired = false, Description = "沿径向由圆心向外的边缘灰度过渡类型：positive（暗到亮）、negative（亮到暗）或 all（双向，默认）。")]
[OutputPort("Points", "边缘点列表", PortDataType.Any, Description = "检出的圆弧亚像素边缘点列表（List<ArcCaliperPoint>，每项含像素坐标 X/Y(px)、角度 Angle(deg)、标称半径 Radius(px) 与梯度对比度 Contrast）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了圆弧路径、圆心标记与检出边缘点的可视化图像。")]
public class ArcCaliperOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ArcCaliper;

    public ArcCaliperOperator(ILogger<ArcCaliperOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Image required."));

        var image = imageWrapper.GetMat();
        if (image.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is empty."));

        int cx = GetInt(inputs, "CenterX", image.Width / 2);
        int cy = GetInt(inputs, "CenterY", image.Height / 2);
        int radius = GetInt(inputs, "Radius", Math.Min(image.Width, image.Height) / 4);
        double startAngle = GetDouble(inputs, "StartAngle", 0);
        double endAngle = GetDouble(inputs, "EndAngle", 360);
        string transition = GetString(inputs, "Transition", "all").ToLower();

        if (radius <= 0)
            return Task.FromResult(OperatorExecutionOutput.Failure("Radius must be greater than zero."));

        if (!double.IsFinite(startAngle) || !double.IsFinite(endAngle))
            return Task.FromResult(OperatorExecutionOutput.Failure("StartAngle and EndAngle must be finite."));

        double normalizedStartAngle = NormalizeAngleDegrees(startAngle);
        double arcSpan = ComputePositiveArcSpanDegrees(startAngle, endAngle);
        if (arcSpan <= 1e-6)
            return Task.FromResult(OperatorExecutionOutput.Failure("Arc span must be greater than zero."));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        using var gray = image.Channels() == 3 ? image.CvtColor(ColorConversionCodes.BGR2GRAY) : image.Clone();

        var points = new List<ArcCaliperPoint>();
        const double angleStep = 1.0;
        int steps = Math.Max(1, (int)Math.Ceiling(arcSpan / angleStep));
        int accessibleSamples = 0;

        for (int i = 0; i <= steps; i++)
        {
            double angle = normalizedStartAngle + (arcSpan * i / steps);
            double rad = angle * Math.PI / 180.0;
            double sampleX = cx + radius * Math.Cos(rad);
            double sampleY = cy + radius * Math.Sin(rad);

            if (IsWithinSamplingRegion(gray, sampleX, sampleY))
            {
                accessibleSamples++;
            }

            if (TryLocateArcEdge(gray, cx, cy, radius, rad, transition, out double subpixX, out double subpixY, out double contrast))
            {
                points.Add(new ArcCaliperPoint
                {
                    X = subpixX,
                    Y = subpixY,
                    Angle = angle,
                    Radius = radius,
                    Contrast = contrast
                });
            }
        }

        if (accessibleSamples == 0)
            return Task.FromResult(OperatorExecutionOutput.Failure("Arc path lies outside the valid sampling region."));

        stopwatch.Stop();

        var vis = CreateVisualization(image, cx, cy, radius, normalizedStartAngle, normalizedStartAngle + arcSpan, points);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(vis, new Dictionary<string, object>
        {
            { "Points", points },
            { "Count", points.Count },
            { "AverageContrast", points.Count > 0 ? points.Average(p => p.Contrast) : 0 },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        })));
    }

    private bool TryLocateArcEdge(
        Mat gray,
        int cx,
        int cy,
        int radius,
        double angle,
        string transition,
        out double subpixX,
        out double subpixY,
        out double contrast)
    {
        subpixX = cx + radius * Math.Cos(angle);
        subpixY = cy + radius * Math.Sin(angle);
        contrast = 0;

        double dx = Math.Cos(angle);
        double dy = Math.Sin(angle);
        double px = subpixX;
        double py = subpixY;

        if (!IsWithinSamplingRegion(gray, px, py))
        {
            return false;
        }

        const double searchHalfLength = 6.0;
        const double averagingThickness = 5.0;
        const int sampleCount = 33;
        var start = new Point2d(px - (dx * searchHalfLength), py - (dy * searchHalfLength));
        var end = new Point2d(px + (dx * searchHalfLength), py + (dy * searchHalfLength));
        var profile = IndustrialCaliperKernel.SampleBandProfile(gray, start, end, averagingThickness, sampleCount);
        var threshold = Math.Max(6.0, IndustrialCaliperKernel.EstimateEdgeThreshold(profile, minimumThreshold: 4.0));
        var polarity = transition switch
        {
            "positive" => "DarkToLight",
            "negative" => "LightToDark",
            _ => "Both"
        };

        var edges = IndustrialCaliperKernel.DetectEdges(profile, threshold, polarity, sigma: 1.2);
        if (edges.Count == 0)
        {
            return false;
        }

        var bestEdge = edges.OrderByDescending(edge => edge.Strength).First();
        var point = IndustrialCaliperKernel.InterpolatePosition(start, end, bestEdge.Position, sampleCount);
        subpixX = point.X;
        subpixY = point.Y;
        contrast = bestEdge.Strength;
        return true;
    }

    private static bool IsWithinSamplingRegion(Mat gray, double px, double py)
    {
        return px >= 6 && px < gray.Width - 6 && py >= 6 && py < gray.Height - 6;
    }

    private static double NormalizeAngleDegrees(double angle)
    {
        var normalized = angle % 360.0;
        return normalized < 0 ? normalized + 360.0 : normalized;
    }

    private static double ComputePositiveArcSpanDegrees(double startAngle, double endAngle)
    {
        const double epsilon = 1e-6;
        var rawSpan = endAngle - startAngle;
        if (Math.Abs(rawSpan) <= epsilon)
        {
            return 0.0;
        }

        if (Math.Abs(rawSpan) > 360.0)
        {
            rawSpan %= 360.0;
            if (Math.Abs(rawSpan) <= epsilon)
            {
                return 360.0;
            }
        }

        while (rawSpan < 0.0)
        {
            rawSpan += 360.0;
        }

        return rawSpan;
    }

    private Mat CreateVisualization(Mat image, int cx, int cy, int radius, double start, double end, List<ArcCaliperPoint> points)
    {
        var vis = image.Channels() == 1 ? image.CvtColor(ColorConversionCodes.GRAY2BGR) : image.Clone();

        // 绘制圆弧
        double arcStart = Math.Min(start, end) * Math.PI / 180;
        double arcEnd = Math.Max(start, end) * Math.PI / 180;
        Cv2.Ellipse(vis, new Point(cx, cy), new Size(radius, radius), 0, start, end, new Scalar(0, 255, 255), 1);

        // 绘制中心
        Cv2.Circle(vis, new Point(cx, cy), 3, new Scalar(0, 0, 255), -1);

        // 绘制检测点
        foreach (var pt in points)
        {
            Cv2.Circle(vis, new Point((int)pt.X, (int)pt.Y), 3, new Scalar(0, 255, 0), -1);
        }

        Cv2.PutText(vis, $"Edges: {points.Count}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);
        return vis;
    }

    private int GetInt(Dictionary<string, object>? inputs, string key, int defaultVal) =>
        inputs?.TryGetValue(key, out var v) == true && v is int i ? i : defaultVal;

    private double GetDouble(Dictionary<string, object>? inputs, string key, double defaultVal) =>
        inputs?.TryGetValue(key, out var v) == true ? Convert.ToDouble(v) : defaultVal;

    private string GetString(Dictionary<string, object>? inputs, string key, string defaultVal) =>
        inputs?.TryGetValue(key, out var v) == true ? v?.ToString() ?? defaultVal : defaultVal;

    public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
}

public class ArcCaliperPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Angle { get; set; }
    public double Radius { get; set; }
    public double Contrast { get; set; }
}
