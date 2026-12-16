// ParallelLineFindOperator.cs
// 平行线查找算子
// 在图像或候选线段集合中检测满足几何约束的最优平行线对

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "平行线查找",
    Description = "在图像或外部候选线段集合中查找满足角度、真实法向间距与纵向重叠率约束的最佳平行线对。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "parallel",
    Keywords = new[] { "parallel", "dual edge", "rails", "平行线" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "同向共享基准系法向垂距与纵向重叠平行线对优选",
    CoreApi = "OperatorImageDepthHelper 灰度8位量化 + OpenCvSharp.GaussianBlur + Canny + MorphologyEx(Close) + HoughLinesP + ParallelLineFindCore 同向对齐/共享法向垂距/纵向投影重叠评分",
    ImplementationStrategy = "支持 8U/16U/32F（1/3/4 通道）输入图像（浮点非有限值前置拦截）转换并量化至 CV_8UC1 工作域执行高斯平滑、Canny 边缘提取、3x3 闭运算与概率霍夫线段提取（或直接接收外部候选线段集合）；候选对配对时先将反向线段翻转至同向建立共享切向与单位法向，严格依据共享法向真实垂距（及重叠走廊两端非交叉同侧垂距）执行 [MinDistance, MaxDistance] 门禁，并结合无向夹角平行度、纵向投影重叠率与有效重叠长度确定性选出最优平行线对与同向中心线。",
    TimeComplexity = "Image 模式为 O(W*H + K^2)，ExternalLines 模式为 O(K^2)，其中 K 为剪枝后保留的候选线段数（K <= 64）",
    TypicalLatency = "Image 模式通常 2~10 ms，ExternalLines 模式 < 0.2 ms",
    SpaceComplexity = "O(W*H + K)（量化灰度/边缘缓冲、CV_8UC3 可视化画布与候选线段列表）",
    SuitableUseCases = new[]
    {
        "导轨、引脚两侧边、狭缝、PCB 走线等具有清晰双侧直线边缘的平行线对及中心线定位。",
        "为下游宽度测量或边缘间距缺陷检测算子提供方向已对齐的 Line1 / Line2 / CenterLine 基准边线。"
    },
    UnsuitableUseCases = new[]
    {
        "大幅弯曲弧线边缘或梯度极弱、断裂严重导致线段长度低于 MinLength 的目标。",
        "两条纵向投影重叠比例低于 MinOverlapRatio 的远端错位短线段。"
    },
    KnownLimitations = new[]
    {
        "16U/32F 输入在内部霍夫边缘提取前会仿射量化至 8 位灰度工作域，CannyLowThreshold 与 CannyHighThreshold 定义在 0~255 工作域内。",
        "两条候选线段在共享切向上的纵向投影重叠率须不低于 MinOverlapRatio 且有限线段不交叉才会参与配对。",
        "主端口输出最优 1 对平行线（检出时 PairCount 为 1，未检出时为 0），完整排序候选对列表写入输出字典 Pairs。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ParallelLineFindImageContractProvider))]
[OperatorGenerationDependency(typeof(ParallelLineFindCore))]
[OperatorGenerationDependency(typeof(ParallelLineFindImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测或可视化绘制平行线对的输入图像，支持 8U/16U/32F 的 1/3/4 通道灰度图或彩色图。")]
[InputPort("Lines", "候选线段集合", PortDataType.Any, IsRequired = false, Description = "可选外部候选线段集合（IEnumerable<LineData>、端点字典列表或 JsonElement 数组）；InputMode 为 ExternalLines 时使用该集合跳过内部 Canny/Hough 提取。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "在 8 位 BGR 画布上分别以绿色、蓝色与青色绘制最优平行线对 Line1、Line2 及对齐中心线 CenterLine 的可视化图像。")]
[OutputPort("Line1", "直线1", PortDataType.LineData, Description = "最优平行线对中的第一条线段端点数据（LineData）；未检出时为零长度默认对象。")]
[OutputPort("Line2", "直线2", PortDataType.LineData, Description = "最优平行线对中已翻转至与 Line1 同向的第二条线段端点数据（LineData）；未检出时为零长度默认对象。")]
[OutputPort("CenterLine", "中心线", PortDataType.LineData, Description = "最优平行线对在纵向重叠走廊内的同向对齐中心线（LineData）；未检出时为零长度默认对象。")]
[OutputPort("Distance", "Distance", PortDataType.Float, Description = "检出平行线对在共享单位法向上的真实垂直间距（单位：px）；未检出时为 0。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "检出两条近似平行线折叠至 [0°, 90°] 的无向夹角偏差（单位：°，范围 0~AngleTolerance）；未检出时为 0。")]
[OutputPort("PairCount", "平行线对数", PortDataType.Integer, Description = "最佳平行线对检出计数（检出最佳线对时为 1，未检出时为 0）。")]
[OutputPort("Found", "是否检出", PortDataType.Boolean, Description = "是否成功检出满足约束的平行线对。")]
[OperatorParam("InputMode", "输入来源", "enum", DefaultValue = "Image", Options = new[] { "Image|图像霍夫提取", "ExternalLines|外部线段集合" }, Description = "候选线段来源：Image 对输入图像执行内部 Canny 与概率霍夫直线提取，ExternalLines 直接对 Lines 端口输入的线段集合配对。")]
[OperatorParam("AngleTolerance", "Angle Tolerance", "double", DefaultValue = 5.0, Min = 0.0, Max = 45.0, Description = "判定两条线段近似平行的最大允许无向方向夹角偏差阈值（0.0~45.0°）。")]
[OperatorParam("MinLength", "Min Length", "double", DefaultValue = 40.0, Min = 1.0, Max = 100000.0, Description = "参与提取与平行配对的最短线段长度阈值（单位：px，1.0~100000.0）。")]
[OperatorParam("MinDistance", "Min Distance", "double", DefaultValue = 2.0, Min = 0.0, Max = 100000.0, Description = "两条平行线段之间允许的最小真实法向垂直间距下限（单位：px，>= 0 且须不大于 MaxDistance）。")]
[OperatorParam("MaxDistance", "Max Distance", "double", DefaultValue = 200.0, Min = 0.001, Max = 100000.0, Description = "两条平行线段之间允许的最大真实法向垂直间距上限（单位：px，> 0 且须不小于 MinDistance）。")]
[OperatorParam("MinOverlapRatio", "最小纵向重叠率", "double", DefaultValue = 0.25, Min = 0.05, Max = 1.0, Description = "两条线段在共享切向上的纵向投影重叠长度占较短线段长度的最小比例（0.05~1.0）。")]
[OperatorParam("CannyLowThreshold", "Canny低阈值", "double", DefaultValue = 60.0, Min = 0.0, Max = 255.0, Description = "仅 Image 模式生效：Canny 边缘提取低滞后阈值（0~255，须不大于 CannyHighThreshold）。")]
[OperatorParam("CannyHighThreshold", "Canny高阈值", "double", DefaultValue = 180.0, Min = 0.0, Max = 255.0, Description = "仅 Image 模式生效：Canny 边缘提取高滞后阈值（0~255，须不小于 CannyLowThreshold）。")]
[OperatorParam("HoughThreshold", "霍夫累加阈值", "int", DefaultValue = 80, Min = 1, Max = 5000, Description = "仅 Image 模式生效：概率霍夫变换累加器投票阈值（1~5000）。")]
[OperatorParam("MaxLineGap", "最大断裂间隙", "double", DefaultValue = 10.0, Min = 0.0, Max = 10000.0, Description = "仅 Image 模式生效：同一直线上允许桥接的最大断裂像素间隙（0~10000 px）。")]
[OperatorParameterRule("CannyLowThreshold", DisabledWhenAll = new[] { "InputMode!=Image" }, HiddenWhenAll = new[] { "InputMode!=Image" }, IgnoredWhenAll = new[] { "InputMode!=Image" }, ReasonCode = "PARALLEL_LINE_CANNY_LOW_ONLY_IN_IMAGE_MODE")]
[OperatorParameterRule("CannyHighThreshold", DisabledWhenAll = new[] { "InputMode!=Image" }, HiddenWhenAll = new[] { "InputMode!=Image" }, IgnoredWhenAll = new[] { "InputMode!=Image" }, ReasonCode = "PARALLEL_LINE_CANNY_HIGH_ONLY_IN_IMAGE_MODE")]
[OperatorParameterRule("HoughThreshold", DisabledWhenAll = new[] { "InputMode!=Image" }, HiddenWhenAll = new[] { "InputMode!=Image" }, IgnoredWhenAll = new[] { "InputMode!=Image" }, ReasonCode = "PARALLEL_LINE_HOUGH_THRESHOLD_ONLY_IN_IMAGE_MODE")]
[OperatorParameterRule("MaxLineGap", DisabledWhenAll = new[] { "InputMode!=Image" }, HiddenWhenAll = new[] { "InputMode!=Image" }, IgnoredWhenAll = new[] { "InputMode!=Image" }, ReasonCode = "PARALLEL_LINE_MAX_GAP_ONLY_IN_IMAGE_MODE")]
public class ParallelLineFindOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ParallelLineFind;

    public ParallelLineFindOperator(ILogger<ParallelLineFindOperator> logger) : base(logger)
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

        if ((src.Depth() == MatType.CV_32F || src.Depth() == MatType.CV_64F) &&
            !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image contains non-finite values (NaN or Infinity)."));
        }

        if (!IsSupportedImageLayout(src, out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (!ParallelLineFindCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        ParallelLineSearchResult searchResult;
        if (parameters.InputMode == ParallelLineInputMode.ExternalLines)
        {
            if (!ParallelLineFindCore.TryResolveExternalLines(inputs, out var externalLines, out var linesError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(linesError));
            }

            searchResult = ParallelLineFindCore.FindParallelLines(
                externalLines,
                parameters,
                deduplicateDoubleEdges: false,
                cancellationToken);
        }
        else
        {
            if (!TryExtractHoughSegments(src, parameters, cancellationToken, out var houghLines, out var extractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(extractError));
            }

            searchResult = ParallelLineFindCore.FindParallelLines(
                houghLines,
                parameters,
                deduplicateDoubleEdges: true,
                cancellationToken);
        }

        Mat? resultImage = null;
        try
        {
            resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
            if (searchResult.Found && searchResult.BestPair is not null)
            {
                var line1 = searchResult.BestPair.AlignedLine1;
                var line2 = searchResult.BestPair.AlignedLine2;
                var centerLine = searchResult.BestPair.CenterLine;

                Cv2.Line(
                    resultImage,
                    new Point((int)Math.Round(line1.StartX), (int)Math.Round(line1.StartY)),
                    new Point((int)Math.Round(line1.EndX), (int)Math.Round(line1.EndY)),
                    new Scalar(0, 255, 0),
                    2);
                Cv2.Line(
                    resultImage,
                    new Point((int)Math.Round(line2.StartX), (int)Math.Round(line2.StartY)),
                    new Point((int)Math.Round(line2.EndX), (int)Math.Round(line2.EndY)),
                    new Scalar(255, 0, 0),
                    2);
                Cv2.Line(
                    resultImage,
                    new Point((int)Math.Round(centerLine.StartX), (int)Math.Round(centerLine.StartY)),
                    new Point((int)Math.Round(centerLine.EndX), (int)Math.Round(centerLine.EndY)),
                    new Scalar(255, 255, 0),
                    1);
            }

            var output = ParallelLineFindCore.BuildOutputDictionary(searchResult);
            var imageOutput = CreateImageOutput(resultImage, output);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
        }
        catch
        {
            resultImage?.Dispose();
            throw;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ParallelLineFindCore.Validate(@operator);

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

    private static bool TryExtractHoughSegments(
        Mat src,
        ParallelLineFindParameters parameters,
        CancellationToken cancellationToken,
        out LineData[] segments,
        out string error)
    {
        segments = Array.Empty<LineData>();
        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        Mat gray8;
        try
        {
            gray8 = OperatorImageDepthHelper.ConvertSingleChannelToByte(gray, out _, out _);
        }
        catch (InvalidOperationException ex)
        {
            error = ex.Message;
            return false;
        }

        using (gray8)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var blurred = new Mat();
            Cv2.GaussianBlur(gray8, blurred, new Size(5, 5), 0);
            using var edge = new Mat();
            Cv2.Canny(blurred, edge, parameters.CannyLowThreshold, parameters.CannyHighThreshold);
            using var closed = new Mat();
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
            Cv2.MorphologyEx(edge, closed, MorphTypes.Close, kernel);

            var rawLines = Cv2.HoughLinesP(
                closed,
                1.0,
                Math.PI / 180.0,
                parameters.HoughThreshold,
                parameters.MinLength,
                parameters.MaxLineGap);

            if (rawLines is { Length: > 0 })
            {
                segments = rawLines
                    .Select(line => new LineData(line.P1.X, line.P1.Y, line.P2.X, line.P2.Y))
                    .ToArray();
            }

            error = string.Empty;
            return true;
        }
    }
}
