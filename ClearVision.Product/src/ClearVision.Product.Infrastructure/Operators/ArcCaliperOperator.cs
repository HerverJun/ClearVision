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
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "径向条带剖面圆弧边缘亚像素扫描",
    CoreApi = "ArcCaliperCore -> IndustrialCaliperKernel.SampleBandProfile -> CaliperMeasurementEngine.EstimateStepEdgeThreshold / DetectEdgesGaussianDerivative -> TrySelectEdge -> InterpolatePosition, OperatorImageDepthHelper",
    ImplementationStrategy = "按可配置角度步长沿圆弧路径生成径向法线扫描线（360° 闭合整圆自动消除 0°/360° 接缝重复点），校验径向搜索半长与切向平均厚度四角包络完整落在有效双线性插值域内后，对 8U 原生灰度或 16U/32F 仿射映射至 [0, 255] 的 CV_32FC1 工作图提取径向灰度剖面，执行高斯导数极性边缘检测与多策略（最强/最内/最外/最贴近标称半径）择优插值，输出图像亚像素坐标与实测亚像素半径。",
    TimeComplexity = "O(A*S)（A 为圆弧角度采样步数，S 为单条径向剖面采样规模）",
    TypicalLatency = "31 个合成 Golden 基准用例实测平均 4.169 ms，最大 5.747 ms",
    SpaceComplexity = "O(W*H + S + P)（灰度/可视化图像缓冲、单剖面数组 S 及检出边缘点集 P）",
    SuitableUseCases = new[] { "圆心、半径及角度搜索跨度已由上游定位约束的圆弧或环形零件内外边缘点集亚像素采集。" },
    UnsuitableUseCases = new[] { "无先验圆心与半径估计的未知圆全局搜索（应改用圆测量算子）。", "低纹理弱对比度圆弧且下游要求对无边缘响应返回显式低置信度失败的场景。" },
    KnownLimitations = new[] { "径向搜索半长叠加切向平均厚度包络越出图像有效像素中心 [0, W-1]×[0, H-1] 的方位角会被跳过；若整段圆弧均无可采样条带则返回显式越界失败。", "16U 与 32F 输入按单帧有效值区间仿射映射至 [0, 255] 浮点工作域以对齐 MinEdgeContrast 量纲，平坦常值图像直接映射为 0。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ArcCaliperImageContractProvider))]
[OperatorGenerationDependency(typeof(ArcCaliperCore))]
[OperatorGenerationDependency(typeof(ArcCaliperImageContractProvider))]
[OperatorGenerationDependency(typeof(CaliperMeasurementEngine))]
[OperatorGenerationDependency(typeof(IndustrialCaliperKernel))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待沿圆弧路径扫描边缘的输入图像（支持 CV_8U、CV_16U、CV_32F 的 1/3/4 通道图像）。")]
[InputPort("CenterX", "圆弧中心 X", PortDataType.Integer, IsRequired = false, Description = "圆弧扫描路径的圆心 X 像素坐标（px），未连接时优先使用节点参数 CenterX（当参数 Radius > 0 时），否则回退取图像宽度中心。")]
[InputPort("CenterY", "圆弧中心 Y", PortDataType.Integer, IsRequired = false, Description = "圆弧扫描路径的圆心 Y 像素坐标（px），未连接时优先使用节点参数 CenterY（当参数 Radius > 0 时），否则回退取图像高度中心。")]
[InputPort("Radius", "圆弧半径", PortDataType.Integer, IsRequired = false, Description = "圆弧扫描路径的标称半径（px，须大于 0），未连接时优先使用节点参数 Radius（>0 时生效，0 表示回退取图像短边的 1/4）。")]
[InputPort("StartAngle", "起始角度", PortDataType.Float, IsRequired = false, Description = "圆弧扫描起始角度（deg，默认 0°），未连接时回退使用节点参数 StartAngle 并自动归一化至 [0°, 360°)。")]
[InputPort("EndAngle", "终止角度", PortDataType.Float, IsRequired = false, Description = "圆弧扫描终止角度（deg，默认 360°），未连接时回退使用节点参数 EndAngle 并与起始角度构成正方向圆弧扫描跨度。")]
[InputPort("Transition", "极性过渡", PortDataType.String, IsRequired = false, Description = "沿径向由圆心向外的边缘灰度过渡类型：positive/darktolight（暗到亮）、negative/lighttodark（亮到暗）或 all/both（双向，默认），未连接时回退使用节点参数 Transition。")]
[OutputPort("Points", "边缘点列表", PortDataType.Any, Description = "检出的圆弧亚像素边缘点列表（List<ArcCaliperPoint>，每项含像素坐标 X/Y(px)、角度 Angle(deg)、实测亚像素半径 Radius(px) 与梯度对比度 Contrast）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了圆弧路径、圆心标记与检出边缘点的 CV_8UC3 可视化图像。")]
[OperatorParam("CenterX", "圆弧中心 X(px)", "int", DefaultValue = 0, Description = "未连接 CenterX 端口且 Radius 参数大于 0 时使用的圆弧圆心 X 像素坐标（px）。")]
[OperatorParam("CenterY", "圆弧中心 Y(px)", "int", DefaultValue = 0, Description = "未连接 CenterY 端口且 Radius 参数大于 0 时使用的圆弧圆心 Y 像素坐标（px）。")]
[OperatorParam("Radius", "标称半径(px)", "int", DefaultValue = 0, Min = 0, Description = "未连接 Radius 端口时使用的圆弧标称半径（px）；设为 0 表示自动回退取图像中心及短边 1/4 半径，大于 0 时启用参数 CenterX/CenterY/Radius。")]
[OperatorParam("StartAngle", "起始角度(度)", "double", DefaultValue = 0.0, Description = "未连接 StartAngle 端口时的圆弧扫描起始角度（deg，默认 0°）。")]
[OperatorParam("EndAngle", "终止角度(度)", "double", DefaultValue = 360.0, Description = "未连接 EndAngle 端口时的圆弧扫描终止角度（deg，默认 360°）。")]
[OperatorParam("Transition", "极性过渡", "enum", DefaultValue = "all", Options = new[] { "all|双向(任意极性)", "positive|暗到亮(Positive)", "negative|亮到暗(Negative)" }, Description = "未连接 Transition 端口时沿径向由圆心向外的边缘灰度过渡极性。")]
[OperatorParam("AngleStep", "角度步长(度)", "double", DefaultValue = 1.0, Min = 0.1, Max = 90.0, Description = "沿圆弧路径生成径向卡尺扫描线的角度步长（deg，范围 0.1~90.0，默认 1.0°）。")]
[OperatorParam("SearchHalfLength", "径向搜索半长(px)", "double", DefaultValue = 6.0, Min = 2.0, Max = 200.0, Description = "以标称圆弧半径为中心沿径向内外延伸的法线搜索半长（px，范围 2.0~200.0，默认 6.0 px）。")]
[OperatorParam("AveragingThickness", "切向平均厚度(px)", "double", DefaultValue = 5.0, Min = 1.0, Max = 50.0, Description = "垂直于径向扫描线的切向投影条带平均厚度（px，范围 1.0~50.0，默认 5.0 px）。")]
[OperatorParam("MinEdgeContrast", "最小边缘对比度", "double", DefaultValue = 6.0, Min = 1.0, Max = 255.0, Description = "0~255 灰度量纲下的边缘梯度对比度下限阈值（范围 1.0~255.0，默认 6.0）。")]
[OperatorParam("SelectionMode", "边缘选择策略", "enum", DefaultValue = "Strongest", Options = new[] { "Strongest|最强对比度", "Innermost|最靠圆心(内侧)", "Outermost|最远圆心(外侧)", "ClosestToNominal|最贴近标称半径" }, Description = "单条径向扫描线上检出多个候选边缘时的选取策略：最强对比度、最靠圆心(内侧)、最远圆心(外侧)或最贴近标称半径。")]
[OperatorParameterRule("CenterX", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "CenterX" }, ReasonCode = "ARC_CALIPER_GEOMETRY_FALLBACK_PARAM")]
[OperatorParameterRule("CenterY", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "CenterY" }, ReasonCode = "ARC_CALIPER_GEOMETRY_FALLBACK_PARAM")]
[OperatorParameterRule("Radius", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "Radius" }, ReasonCode = "ARC_CALIPER_GEOMETRY_FALLBACK_PARAM")]
[OperatorParameterRule("StartAngle", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "StartAngle" }, ReasonCode = "ARC_CALIPER_GEOMETRY_FALLBACK_PARAM")]
[OperatorParameterRule("EndAngle", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "EndAngle" }, ReasonCode = "ARC_CALIPER_GEOMETRY_FALLBACK_PARAM")]
[OperatorParameterRule("Transition", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "Transition" }, ReasonCode = "ARC_CALIPER_GEOMETRY_FALLBACK_PARAM")]
public class ArcCaliperOperator : OperatorBase
{
    private const int SafeFixedPointDrawLimit = 16_384;

    public override OperatorType OperatorType => OperatorType.ArcCaliper;

    public ArcCaliperOperator(ILogger<ArcCaliperOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!ArcCaliperCore.TryResolveParameters(@operator, out var scanParams, out var paramError))
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Image required."));

        var image = imageWrapper.GetMat();
        if (image.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is empty."));

        if (!ArcCaliperCore.TryResolveInputs(@operator, inputs, image.Width, image.Height, out var scanInputs, out var inputError))
            return Task.FromResult(OperatorExecutionOutput.Failure(inputError));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        using var singleChannelGray = OperatorImageDepthHelper.EnsureSingleChannelGray(image);
        Mat? scaledWorkingGray = null;
        try
        {
            var workingGray = singleChannelGray;
            if (singleChannelGray.Depth() != MatType.CV_8U)
            {
                scaledWorkingGray = CreateScaledFloatWorkingMat(singleChannelGray);
                workingGray = scaledWorkingGray;
            }

            var sampleAngles = ArcCaliperCore.BuildSampleAnglesDegrees(
                scanInputs.NormalizedStartAngle,
                scanInputs.ArcSpan,
                scanParams.AngleStep);
            var sampleCount = ArcCaliperCore.ComputeSampleCount(scanParams.SearchHalfLength);
            var points = new List<ArcCaliperPoint>(sampleAngles.Length);
            var accessibleSamples = 0;

            for (var i = 0; i < sampleAngles.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var angleDeg = sampleAngles[i];
                var angleRad = angleDeg * Math.PI / 180.0;
                var (startX, startY, endX, endY) = ArcCaliperCore.ComputeRadialScanEndpoints(
                    scanInputs.CenterX,
                    scanInputs.CenterY,
                    scanInputs.Radius,
                    angleRad,
                    scanParams.SearchHalfLength);

                if (!ArcCaliperCore.IsBandWithinImage(
                        workingGray.Width,
                        workingGray.Height,
                        startX,
                        startY,
                        endX,
                        endY,
                        scanParams.AveragingThickness))
                {
                    continue;
                }

                accessibleSamples++;

                if (TryLocateArcEdge(
                        workingGray,
                        startX,
                        startY,
                        endX,
                        endY,
                        sampleCount,
                        scanInputs.Polarity,
                        scanParams,
                        cancellationToken,
                        out var subpixX,
                        out var subpixY,
                        out var contrast))
                {
                    points.Add(new ArcCaliperPoint
                    {
                        X = subpixX,
                        Y = subpixY,
                        Angle = angleDeg,
                        Radius = ArcCaliperCore.ComputeMeasuredRadius(scanInputs.CenterX, scanInputs.CenterY, subpixX, subpixY),
                        Contrast = contrast
                    });
                }
            }

            if (accessibleSamples == 0)
                return Task.FromResult(OperatorExecutionOutput.Failure("Arc path lies outside the valid sampling region."));

            stopwatch.Stop();

            Mat? vis = null;
            try
            {
                vis = CreateVisualization(
                    image,
                    singleChannelGray,
                    scanInputs.CenterX,
                    scanInputs.CenterY,
                    scanInputs.Radius,
                    scanInputs.NormalizedStartAngle,
                    scanInputs.NormalizedStartAngle + scanInputs.ArcSpan,
                    sampleAngles,
                    points);

                var output = CreateImageOutput(vis, new Dictionary<string, object>
                {
                    { "Points", points },
                    { "Count", points.Count },
                    { "AverageContrast", points.Count > 0 ? points.Average(static p => p.Contrast) : 0.0 },
                    { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
                });
                vis = null;
                return Task.FromResult(OperatorExecutionOutput.Success(output));
            }
            finally
            {
                vis?.Dispose();
            }
        }
        finally
        {
            scaledWorkingGray?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ArcCaliperCore.ValidateParameters(@operator);

    private static bool TryLocateArcEdge(
        Mat workingGray,
        double startX,
        double startY,
        double endX,
        double endY,
        int sampleCount,
        string polarity,
        ArcCaliperScanParameters scanParams,
        CancellationToken cancellationToken,
        out double subpixX,
        out double subpixY,
        out double contrast)
    {
        subpixX = 0.0;
        subpixY = 0.0;
        contrast = 0.0;

        var start = new Point2d(startX, startY);
        var end = new Point2d(endX, endY);
        var profile = IndustrialCaliperKernel.SampleBandProfile(
            workingGray,
            start,
            end,
            scanParams.AveragingThickness,
            sampleCount,
            cancellationToken);

        if (!ArcCaliperCore.TryDetectAndSelectEdge(
                profile,
                scanParams.SearchHalfLength,
                polarity,
                scanParams,
                cancellationToken,
                out var selectedEdge))
        {
            return false;
        }

        var point = IndustrialCaliperKernel.InterpolatePosition(start, end, selectedEdge.SamplePosition, sampleCount);
        subpixX = point.X;
        subpixY = point.Y;
        contrast = selectedEdge.Strength;
        return true;
    }

    private static Mat CreateScaledFloatWorkingMat(Mat singleChannelGray)
    {
        var depth = singleChannelGray.Depth();
        if (depth != MatType.CV_16U && depth != MatType.CV_32F)
            throw new InvalidOperationException($"Unsupported image depth: {depth}. Expected CV_8U, CV_16U, or CV_32F.");

        Cv2.MinMaxLoc(singleChannelGray, out double minValue, out double maxValue);
        var (scale, shift) = ArcCaliperCore.ComputeWorkingDomainTransform(minValue, maxValue);
        var working = new Mat();
        try
        {
            singleChannelGray.ConvertTo(working, MatType.CV_32FC1, scale, shift);
            return working;
        }
        catch
        {
            working.Dispose();
            throw;
        }
    }

    private static Mat CreateVisualization(
        Mat sourceImage,
        Mat singleChannelGray,
        int cx,
        int cy,
        int radius,
        double start,
        double end,
        IReadOnlyList<double> sampleAngles,
        IReadOnlyList<ArcCaliperPoint> points)
    {
        Mat vis;
        if (sourceImage.Depth() == MatType.CV_8U)
        {
            vis = OperatorImageDepthHelper.EnsureBgrColor(sourceImage);
        }
        else
        {
            using var gray8u = OperatorImageDepthHelper.ConvertSingleChannelToByte(singleChannelGray, out _, out _);
            vis = OperatorImageDepthHelper.EnsureBgrColor(gray8u);
        }

        try
        {
            if (Math.Abs((long)cx) <= SafeFixedPointDrawLimit &&
                Math.Abs((long)cy) <= SafeFixedPointDrawLimit &&
                radius <= SafeFixedPointDrawLimit)
            {
                Cv2.Ellipse(vis, new Point(cx, cy), new Size(radius, radius), 0, start, end, new Scalar(0, 255, 255), 1);
            }
            else
            {
                DrawLargeRadiusArcOverlay(vis, cx, cy, radius, sampleAngles);
            }

            if (cx >= -16 && cy >= -16 && cx < vis.Width + 16 && cy < vis.Height + 16)
            {
                Cv2.Circle(vis, new Point(cx, cy), 3, new Scalar(0, 0, 255), -1);
            }

            foreach (var pt in points)
            {
                Cv2.Circle(vis, new Point((int)Math.Round(pt.X), (int)Math.Round(pt.Y)), 3, new Scalar(0, 255, 0), -1);
            }

            Cv2.PutText(vis, $"Edges: {points.Count}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);
            return vis;
        }
        catch
        {
            vis.Dispose();
            throw;
        }
    }

    private static void DrawLargeRadiusArcOverlay(Mat vis, int cx, int cy, int radius, IReadOnlyList<double> sampleAngles)
    {
        Point? previous = null;
        for (var i = 0; i < sampleAngles.Count; i++)
        {
            var rad = sampleAngles[i] * Math.PI / 180.0;
            var px = cx + (radius * Math.Cos(rad));
            var py = cy + (radius * Math.Sin(rad));
            if (px < -SafeFixedPointDrawLimit || px > SafeFixedPointDrawLimit ||
                py < -SafeFixedPointDrawLimit || py > SafeFixedPointDrawLimit)
            {
                previous = null;
                continue;
            }

            var current = new Point((int)Math.Round(px), (int)Math.Round(py));
            if (previous.HasValue)
                Cv2.Line(vis, previous.Value, current, new Scalar(0, 255, 255), 1);
            previous = current;
        }
    }
}

public class ArcCaliperPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Angle { get; set; }
    public double Radius { get; set; }
    public double Contrast { get; set; }
}
