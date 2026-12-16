// EdgePairDefectOperator.cs
// 边缘间距缺陷检测算子
// 基于边缘对间距偏差检测缺陷
// 作者：蘅芜君

using System.Runtime.InteropServices;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "边缘间距缺陷检测",
    Description = "沿边缘对采样间距，按期望宽度与容差判定偏差点并输出缺陷数量和最大偏差。",
    CategoryId = OperatorCategoryId.DefectDetection,
    IconName = "edge-pair-defect",
    Keywords = new[] { "edge pair", "notch", "bump", "deviation", "边缘对缺陷" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "双边法向剖面边缘间距凹凸缺陷检测",
    CoreApi = "OperatorImageDepthHelper 灰度8位量化 + OpenCvSharp.Canny/Sobel 二值边缘图 + 可选 HoughLinesP 自动寻边 + 双边同向对齐与精确法向交点截面 + 3x3 局部边缘重定位法向投影测宽 + 连续超差段聚类",
    ImplementationStrategy = "将 8U/16U/32F（1/3/4 通道）输入图像转换并量化至 CV_8UC1 工作域提取 Canny/Sobel 二值边缘图；当显式传入 Line1/Line2 任一端口时严格校验双边几何有效性（禁止静默回退霍夫），未提供时通过 HoughLinesP 自动优选贴近 ExpectedWidth 的平行线对；自动翻转反向 Line2 并对 Line1 均匀采样截面求与 Line2 所在直线的精确法向交点，在自适应法向半径内以 3x3 邻域质心重定位两侧边缘后按基准法向投影计算截面实测宽度，消除反向端点、不等长错位与切向亚像素偏置。",
    TimeComplexity = "提供基准线时为 O(W*H + N*R)；自动寻边时另加霍夫变换与最多 30 条候选线配对开销，其中 N 为采样点数，R 为局部搜索半径",
    TypicalLatency = "通常 1~6 ms（取决于图像尺寸、采样点数与是否启用自动寻边）",
    SpaceComplexity = "O(W*H + N)（8 位量化灰度/二值边缘图与采样偏差数组）",
    SuitableUseCases = new[]
    {
        "引线框架、PCB 铜箔走线、胶条涂布、密封槽或带材两侧边缘的缺口（凹陷）、毛刺（凸起）与宽窄超差检测。",
        "串联在平行线查找或直线测量算子下游，对已知双边区域（含反向或不等长线段）做逐截面法向边缘宽度一致性巡检。"
    },
    UnsuitableUseCases = new[]
    {
        "大幅度弯曲蛇形轨迹的双边宽度检测（基准采样插值基于直线段端点）。",
        "局部毛刺高度超过自适应法向搜索半径 max(4, ceil(max(2*Tolerance, 0.25*ExpectedWidth))) 的极端大变形。"
    },
    KnownLimitations = new[]
    {
        "当某个采样截面在局部搜索半径内未命中二值边缘像素时，会回退使用基准法向预测点并累加 MissingEdgeSampleCount 计数。",
        "16U/32F 输入在边缘提取前会仿射量化至 8 位灰度工作域，CannyLowThreshold/CannyHighThreshold 与 SobelThreshold 均定义在 0~255 工作域内。",
        "DefectCount 统计的是连续超出 Tolerance 的采样区间段数，而非离散超差采样点个数。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(EdgePairDefectImageContractProvider))]
[OperatorGenerationDependency(typeof(EdgePairDefectCore))]
[OperatorGenerationDependency(typeof(EdgePairDefectImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测双边间距缺陷的输入图像，支持 8U/16U/32F 的 1/3/4 通道灰度图或彩色图。")]
[InputPort("Line1", "边缘直线1", PortDataType.LineData, IsRequired = false, Description = "可选第一条基准边线（LineData、端点字典或 JsonElement）；显式提供任一边线时须同时提供有效 Line1 与 Line2。")]
[InputPort("Line2", "边缘直线2", PortDataType.LineData, IsRequired = false, Description = "可选第二条基准边线（LineData、端点字典或 JsonElement），应与 Line1 近似平行（反向或不等长线段内部自动法向对齐）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了绿/蓝对齐基准边线、红色超差缺陷中点标记及缺陷段数/最大偏差文本的 8 位 BGR 可视化图像。")]
[OutputPort("DefectCount", "缺陷段数量", PortDataType.Integer, Description = "沿边线采样方向宽度偏差绝对值连续超出 Tolerance 的异常区段数量。")]
[OutputPort("MaxDeviation", "最大偏差", PortDataType.Float, Description = "所有采样位置法向投影实测间距相对于 ExpectedWidth 的最大绝对偏差值（单位：px）。")]
[OutputPort("Deviations", "采样偏差列表", PortDataType.Any, Description = "长度为 NumSamples 的有符号法向宽度偏差列表（List<double>，实测间距减去 ExpectedWidth，单位：px）。")]
[OperatorParam("ExpectedWidth", "Expected Width", "double", DefaultValue = 20.0, Min = 0.0, Max = 100000.0, Description = "两条边缘之间的标准期望像素间距（单位：px，0~100000），同时指导自动寻边与法向偏差计算。")]
[OperatorParam("Tolerance", "Tolerance", "double", DefaultValue = 2.0, Min = 0.0, Max = 100000.0, Description = "允许的间距正负容差上限（单位：px，0~100000）；当 |实测宽度 - ExpectedWidth| > Tolerance 时判为缺陷。")]
[OperatorParam("NumSamples", "Sample Count", "int", DefaultValue = 100, Min = 5, Max = 5000, Description = "沿边缘对纵向均匀分布的法向截面采样点总数量（5~5000）。")]
[OperatorParam("EdgeMethod", "Edge Method", "enum", DefaultValue = "Canny", Options = new[] { "Canny|Canny边缘", "Sobel|Sobel梯度" }, Description = "提取局部边缘像素的算子方法：Canny 边缘更细且定位准，Sobel 梯度阈值化对缓变边缘更宽容。")]
[OperatorParam("CannyLowThreshold", "Canny低阈值", "double", DefaultValue = 60.0, Min = 0.0, Max = 255.0, Description = "仅 Canny 模式生效：Canny 双阈值边缘提取的低滞后阈值（0~255，须不大于 CannyHighThreshold）。")]
[OperatorParam("CannyHighThreshold", "Canny高阈值", "double", DefaultValue = 160.0, Min = 0.0, Max = 255.0, Description = "仅 Canny 模式生效：Canny 双阈值边缘提取的高强边缘阈值（0~255，须不小于 CannyLowThreshold）。")]
[OperatorParam("SobelThreshold", "Sobel二值阈值", "double", DefaultValue = 60.0, Min = 0.0, Max = 255.0, Description = "仅 Sobel 模式生效：Sobel X/Y 梯度幅值加权图的二值化阈值（0~255）。")]
[OperatorParameterRule("CannyLowThreshold", DisabledWhenAll = new[] { "EdgeMethod!=Canny" }, HiddenWhenAll = new[] { "EdgeMethod!=Canny" }, IgnoredWhenAll = new[] { "EdgeMethod!=Canny" }, ReasonCode = "EDGE_PAIR_CANNY_THRESHOLDS_ONLY_WHEN_CANNY")]
[OperatorParameterRule("CannyHighThreshold", DisabledWhenAll = new[] { "EdgeMethod!=Canny" }, HiddenWhenAll = new[] { "EdgeMethod!=Canny" }, IgnoredWhenAll = new[] { "EdgeMethod!=Canny" }, ReasonCode = "EDGE_PAIR_CANNY_THRESHOLDS_ONLY_WHEN_CANNY")]
[OperatorParameterRule("SobelThreshold", DisabledWhenAll = new[] { "EdgeMethod!=Sobel" }, HiddenWhenAll = new[] { "EdgeMethod!=Sobel" }, IgnoredWhenAll = new[] { "EdgeMethod!=Sobel" }, ReasonCode = "EDGE_PAIR_SOBEL_THRESHOLD_ONLY_WHEN_SOBEL")]
public class EdgePairDefectOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.EdgePairDefect;

    public EdgePairDefectOperator(ILogger<EdgePairDefectOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));

        var src = imageWrapper.GetMat();
        if (src.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        if (!IsSupportedImageLayout(src, out var layoutError))
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        if (!EdgePairDefectCore.TryResolveParameters(@operator, out var parameters, out var paramError))
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        if (!EdgePairDefectCore.TryResolveExplicitLines(inputs, out var hasExplicitLines, out var line1, out var line2, out var explicitLineError))
            return Task.FromResult(OperatorExecutionOutput.Failure(explicitLineError));

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        Mat gray8;
        try
        {
            gray8 = OperatorImageDepthHelper.ConvertSingleChannelToByte(gray, out _, out _);
        }
        catch (InvalidOperationException ex)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(ex.Message));
        }

        using (gray8)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var edgeMap = BuildEdgeMap(gray8, parameters);

            if (!hasExplicitLines && !TryDetectLinesFromEdgeMap(edgeMap, parameters, out line1, out line2))
                return Task.FromResult(OperatorExecutionOutput.Failure("Failed to resolve Line1/Line2 for edge-pair inspection"));

            var edgeBuffer = ExtractByteBuffer(edgeMap);
            if (!EdgePairDefectCore.TryInspectEdgePair(
                    edgeBuffer, edgeMap.Cols, edgeMap.Rows, line1, line2,
                    parameters.ExpectedWidth, parameters.Tolerance, parameters.NumSamples,
                    cancellationToken, out var inspection, out var inspectError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(inspectError));
            }

            Mat? result = null;
            try
            {
                result = CreateVisualizationImage(src, gray8);
                Cv2.Line(result,
                    new Point((int)Math.Round(inspection.AlignedLine1.StartX), (int)Math.Round(inspection.AlignedLine1.StartY)),
                    new Point((int)Math.Round(inspection.AlignedLine1.EndX), (int)Math.Round(inspection.AlignedLine1.EndY)),
                    new Scalar(0, 255, 0), 2);
                Cv2.Line(result,
                    new Point((int)Math.Round(inspection.AlignedLine2.StartX), (int)Math.Round(inspection.AlignedLine2.StartY)),
                    new Point((int)Math.Round(inspection.AlignedLine2.EndX), (int)Math.Round(inspection.AlignedLine2.EndY)),
                    new Scalar(255, 0, 0), 2);

                foreach (var (px, py) in inspection.DefectMarkerPoints)
                    Cv2.Circle(result, new Point(px, py), 3, new Scalar(0, 0, 255), -1);

                Cv2.PutText(result, $"Defects:{inspection.DefectCount} MaxDev:{inspection.MaxDeviation:F2}",
                    new Point(8, 24), HersheyFonts.HersheySimplex, 0.6, new Scalar(255, 255, 255), 2);

                var segmentsPayload = inspection.DefectSegments
                    .Select(s => new Dictionary<string, object>
                    {
                        ["StartIndex"] = s.StartIndex, ["EndIndex"] = s.EndIndex, ["SampleCount"] = s.SampleCount,
                        ["MaxAbsDeviation"] = s.MaxAbsDeviation, ["PeakSignedDeviation"] = s.PeakSignedDeviation,
                        ["CenterX"] = s.CenterX, ["CenterY"] = s.CenterY
                    })
                    .ToList();

                var output = new Dictionary<string, object>
                {
                    ["DefectCount"] = inspection.DefectCount,
                    ["MaxDeviation"] = inspection.MaxDeviation,
                    ["Deviations"] = inspection.Deviations,
                    ["MissingEdgeSampleCount"] = inspection.MissingEdgeSampleCount,
                    ["DefectSegments"] = segmentsPayload
                };

                var imageOutput = CreateImageOutput(result, output);
                result = null;
                return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
            }
            catch
            {
                result?.Dispose();
                throw;
            }
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) => EdgePairDefectCore.Validate(@operator);

    private static bool IsSupportedImageLayout(Mat src, out string error)
    {
        var depth = src.Depth();
        if (depth != MatType.CV_8U && depth != MatType.CV_16U && depth != MatType.CV_32F)
        {
            error = $"Unsupported image bit depth: {depth}. Supported depths are CV_8U, CV_16U, and CV_32F.";
            return false;
        }

        if (src.Channels() is not (1 or 3 or 4))
        {
            error = $"Unsupported image channel count: {src.Channels()}. Supported channel counts are 1, 3, and 4.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryDetectLinesFromEdgeMap(
        Mat edgeMap, EdgePairDefectParameters parameters, out LineData line1, out LineData line2)
    {
        line1 = new LineData();
        line2 = new LineData();
        var segments = Cv2.HoughLinesP(edgeMap, 1, Math.PI / 180, 80, 60, 10);
        if (segments == null || segments.Length < 2) return false;
        var rawLines = segments.Select(s => new LineData(s.P1.X, s.P1.Y, s.P2.X, s.P2.Y)).ToArray();
        return EdgePairDefectCore.TrySelectBestLinePair(rawLines, parameters.ExpectedWidth, parameters.Tolerance, out line1, out line2);
    }

    private static Mat BuildEdgeMap(Mat gray8, EdgePairDefectParameters parameters)
    {
        var edge = new Mat();
        try
        {
            if (parameters.EdgeMethod == EdgePairEdgeMethodKind.Sobel)
            {
                using var gradX = new Mat();
                using var gradY = new Mat();
                using var absX = new Mat();
                using var absY = new Mat();
                Cv2.Sobel(gray8, gradX, MatType.CV_16S, 1, 0);
                Cv2.Sobel(gray8, gradY, MatType.CV_16S, 0, 1);
                Cv2.ConvertScaleAbs(gradX, absX);
                Cv2.ConvertScaleAbs(gradY, absY);
                Cv2.AddWeighted(absX, 0.5, absY, 0.5, 0, edge);
                Cv2.Threshold(edge, edge, parameters.SobelThreshold, 255, ThresholdTypes.Binary);
            }
            else
            {
                Cv2.Canny(gray8, edge, parameters.CannyLowThreshold, parameters.CannyHighThreshold);
            }
            return edge;
        }
        catch
        {
            edge.Dispose();
            throw;
        }
    }

    private static byte[] ExtractByteBuffer(Mat edgeMap)
    {
        var length = checked(edgeMap.Rows * edgeMap.Cols);
        var buffer = new byte[length];
        if (length == 0) return buffer;
        if (edgeMap.IsContinuous())
        {
            Marshal.Copy(edgeMap.Data, buffer, 0, length);
            return buffer;
        }
        using var continuous = edgeMap.Clone();
        Marshal.Copy(continuous.Data, buffer, 0, length);
        return buffer;
    }

    private static Mat CreateVisualizationImage(Mat src, Mat gray8)
    {
        if (src.Depth() == MatType.CV_8U) return OperatorImageDepthHelper.EnsureBgrColor(src);
        if (src.Channels() == 1) return OperatorImageDepthHelper.EnsureBgrColor(gray8);

        using var bgrHighDepth = OperatorImageDepthHelper.EnsureBgrColor(src);
        using var reshaped = bgrHighDepth.Reshape(1);
        Cv2.MinMaxLoc(reshaped, out double minVal, out double maxVal);
        var bgr8 = new Mat();
        try
        {
            if (double.IsFinite(minVal) && double.IsFinite(maxVal) && maxVal > minVal)
            {
                var scale = 255.0 / (maxVal - minVal);
                bgrHighDepth.ConvertTo(bgr8, MatType.CV_8UC3, scale, -minVal * scale);
            }
            else
            {
                bgrHighDepth.ConvertTo(bgr8, MatType.CV_8UC3, 0.0, 0.0);
            }
            return bgr8;
        }
        catch
        {
            bgr8.Dispose();
            throw;
        }
    }
}
