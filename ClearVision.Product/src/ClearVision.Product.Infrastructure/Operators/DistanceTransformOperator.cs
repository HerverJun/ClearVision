// DistanceTransformOperator.cs
// 距离变换算子
// 对标 Halcon: distance_transform
// 作者：AI Assistant

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 距离变换算子 - 计算二值图像中每个像素到最近零像素的距离
/// 对标 Halcon distance_transform
/// </summary>
[OperatorMeta(
    DisplayName = "距离变换",
    Description = "计算每个像素到最近零像素的距离，支持多种距离度量和有符号距离。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "distance-transform",
    Keywords = new[] { "Distance", "Transform", "EDT", "Chamfer", "Signed", "Euclidean" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二值掩膜距离变换与有符号距离场",
    CoreApi = "EnsureSingleChannelGray -> Cv2.CheckRange(32F) -> Cv2.Compare(源值域比例阈值生成 CV_8UC1) -> 极端全前景/全背景有界保护 -> Cv2.DistanceTransform -> Cv2.Subtract(有符号) -> Cv2.MinMaxLoc / Cv2.ApplyColorMap",
    ImplementationStrategy = "将 8U/16U/32F（1/3/4 通道）输入图像转为单通道灰度，按源位深物理标称值域比例映射阈值并通过 Cv2.Compare 直接输出标准 CV_8UC1 二值掩膜（可选极性反转）；对全背景或全前景无零参考像素极端掩膜执行确定性有界距离计算以消除 OpenCV FLT_MAX 溢出，常规混合掩膜按选定距离度量计算前景正距离或前景-背景有符号距离场（SDF），最终输出 CV_32FC1 浮点距离图、最大内切距离及 Position 坐标与 Jet 伪彩可视化图。",
    TimeComplexity = "O(W*H)",
    TypicalLatency = "尚无独立黄金基准实测数据；已由距离变换单元测试覆盖（1080p 图像通常 2~6 ms）",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "需要求解二值掩膜最大内切圆半径、骨架中心候选点或距离场伪彩热力图的区域形态分析。", "阈值稳定分离目标后的前景正距离与背景负距离有符号距离场（SDF）测量。" },
    UnsuitableUseCases = new[] { "无法通过单一全局阈值稳定二值化的复杂灰度纹理图像。", "对延迟极其敏感且需开启有符号距离（需执行两次全图距离变换与矩阵相减）的超高帧率流水线。" },
    KnownLimitations = new[] { "距离计算前会先按 Threshold 与 Invert 二值化输入图像，分割偏差会直接传递至距离场极值。", "MaskSize 仅支持标准 3×3 或 5×5 Chamfer 扫描掩膜；全前景无背景零像素掩膜无图内零参考点，按图像画幅度量上限有界封顶输出。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(DistanceTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(DistanceTransformCore))]
[OperatorGenerationDependency(typeof(DistanceTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待计算距离场的二值图或灰度/彩色图像（支持 8U/16U/32F 的 1/3/4 通道输入，自动转单通道灰度后按源值域比例阈值二值化为 CV_8UC1）。")]
[OutputPort("Image", "距离可视化图", PortDataType.Image, Description = "经 Jet 伪彩色映射并标注最大距离点坐标与数值的 8 位 BGR 可视化图像。")]
[OutputPort("DistanceMap", "浮点距离图", PortDataType.Any, Description = "包装为 ImageWrapper 的单通道 32 位浮点（CV_32FC1）距离矩阵，有符号模式下背景为负值。")]
[OutputPort("MaxDistance", "最大距离", PortDataType.Float, Description = "距离场中的最大像素距离值（px，若设置了最大距离上限则为截断后的最大值）。")]
[OutputPort("MaxLocation", "最大距离位置", PortDataType.Point, Description = "距离场取得最大距离值的像素坐标（Position 值对象，含 X、Y 坐标，对应最大内切中心）。")]
[OperatorParam("DistanceType", "Distance Type", "enum", DefaultValue = "Euclidean", Options = new[] { "Euclidean|Euclidean (L2欧氏距离)", "Manhattan|Manhattan (L1街区距离)", "Chessboard|Chessboard (棋盘距离)", "C|3x3 C (切比雪夫距离)" }, Description = "像素到最近零值背景点的距离度量方式，Euclidean 为标准欧氏几何距离。")]
[OperatorParam("MaskSize", "Mask Size", "int", DefaultValue = 5, Min = 3, Max = 5, Description = "距离变换扫描掩膜尺寸（仅允许 3 或 5：3 为 3×3 快速扫描，5 为 5×5 高精度欧氏近似掩膜）。")]
[OperatorParam("Signed", "Compute Signed Distance", "bool", DefaultValue = false, Description = "是否计算有符号距离场（开启后前景内部距离为正值，背景区域到最近前景边界的距离为负值）。")]
[OperatorParam("Threshold", "Binary Threshold", "double", DefaultValue = 127.0, Min = 0.0, Max = 255.0, Description = "距离变换前的二值化灰度阈值（以 8 位 0~255 为基准，高深位图像自动按比例映射至源物理标称值域）。")]
[OperatorParam("Invert", "Invert Input", "bool", DefaultValue = false, Description = "是否在距离变换前反转二值掩膜极性（开启后计算暗色目标内部到亮色背景的距离）。")]
[OperatorParam("Normalize", "Normalize Output", "bool", DefaultValue = false, Description = "伪彩可视化前是否使用线性归一化拉伸至 0~255（有符号模式下可将负背景至正前景全量程拉伸显示）。")]
[OperatorParam("MaxDistanceLimit", "Max Distance Limit (0=unlimited)", "double", DefaultValue = 0.0, Min = 0.0, Max = 10000.0, Description = "距离场数值截断上限（px，设为 0 表示不限制；大于 0 时超过该值的距离幅值将被截断为该上限）。")]
[OperatorParam("ValidateAnalyticAccuracy", "Validate Analytic Accuracy", "bool", DefaultValue = false, Description = "是否对距离变换结果执行解析真值精度自检并附加误差诊断报告（用于计量标定验证，常规在线检测建议关闭）。")]
public class DistanceTransformOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.DistanceTransform;

    public DistanceTransformOperator(ILogger<DistanceTransformOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!DistanceTransformCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!DistanceTransformCore.IsSupportedImageLayout(depthName, src.Channels(), out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (depthName == DistanceTransformCore.DepthCv32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input CV_32F image contains NaN or Infinity values."));
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);

            var observedMin = 0.0;
            var observedMax = 0.0;
            if (depthName == DistanceTransformCore.DepthCv32F)
            {
                if (!Cv2.CheckRange(gray, quiet: true))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure("Grayscale CV_32F image contains NaN or Infinity values."));
                }

                Cv2.MinMaxLoc(gray, out observedMin, out observedMax);
            }

            if (!DistanceTransformCore.TryResolveNativeThreshold(
                    depthName,
                    parameters.Threshold,
                    observedMin,
                    observedMax,
                    out var nativeThreshold,
                    out var thresholdError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(thresholdError));
            }

            // Cv2.Compare 对任意输入位深始终直接输出 CV_8UC1 (0 / 255) 二值掩膜，且按源物理值域比例比较不使常值白图坍缩为黑图
            using var binary = new Mat();
            Cv2.Compare(gray, new Scalar(nativeThreshold), binary, CmpType.GT);

            if (parameters.Invert)
            {
                Cv2.BitwiseNot(binary, binary);
            }

            var fgCount = Cv2.CountNonZero(binary);
            var extremeEval = DistanceTransformCore.EvaluateMaskOccupancy(
                fgCount,
                binary.Cols,
                binary.Rows,
                parameters.Metric,
                parameters.MaxDistanceLimit);

            Mat? distanceMap = null;
            ImageWrapper? distanceMapWrapper = null;
            Mat? colorResult = null;
            try
            {
                if (extremeEval.IsExtreme)
                {
                    distanceMap = new Mat(binary.Rows, binary.Cols, MatType.CV_32FC1, new Scalar(extremeEval.ConstantDistanceValue));
                }
                else
                {
                    distanceMap = parameters.Signed
                        ? ComputeSignedDistanceTransform(binary, parameters)
                        : ComputeDistanceTransform(binary, parameters);

                    if (parameters.MaxDistanceLimit > 0.0)
                    {
                        Cv2.Min(distanceMap, new Scalar(parameters.MaxDistanceLimit), distanceMap);
                        if (parameters.Signed)
                        {
                            Cv2.Max(distanceMap, new Scalar(-parameters.MaxDistanceLimit), distanceMap);
                        }
                    }
                }

                Cv2.MinMaxLoc(distanceMap, out var minVal, out var maxVal, out _, out var maxLoc);

                var (visScale, visShift) = DistanceTransformCore.ComputeVisualizationTransform(
                    minVal,
                    maxVal,
                    parameters.Normalize);
                using var displayImage = new Mat();
                distanceMap.ConvertTo(displayImage, MatType.CV_8UC1, visScale, visShift);

                colorResult = new Mat();
                Cv2.ApplyColorMap(displayImage, colorResult, ColormapTypes.Jet);

                Cv2.Circle(colorResult, maxLoc, 5, new Scalar(255, 255, 255), -1);
                Cv2.Circle(colorResult, maxLoc, 5, new Scalar(0, 0, 0), 2);
                Cv2.PutText(
                    colorResult,
                    $"Max: {maxVal:F1}",
                    new Point(maxLoc.X + 10, maxLoc.Y),
                    HersheyFonts.HersheySimplex,
                    0.5,
                    new Scalar(255, 255, 255),
                    2);

                stopwatch.Stop();

                var accuracyReport = parameters.ValidateAnalyticAccuracy
                    ? ValidateDistanceAccuracy(distanceMap, binary, parameters)
                    : new Dictionary<string, object>
                    {
                        { "ValidationType", "DistanceTransform" },
                        { "DistanceType", parameters.CanonicalDistanceType },
                        { "SkippedInHotPath", true }
                    };

                var meanDist = Cv2.Mean(distanceMap).Val0;
                var maxLocation = DistanceTransformCore.CreateMaxLocationPosition(maxLoc.X, maxLoc.Y);

                distanceMapWrapper = new ImageWrapper(distanceMap);
                distanceMap = null;

                var resultData = new Dictionary<string, object>
                {
                    { "DistanceMap", distanceMapWrapper },
                    { "MaxDistance", maxVal },
                    { "MaxLocation", maxLocation },
                    { "MinDistance", minVal },
                    { "DistanceType", parameters.CanonicalDistanceType },
                    { "EffectiveMaskSize", parameters.EffectiveOpenCvMaskSize },
                    { "IsSigned", parameters.Signed },
                    { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds },
                    { "ImageWidth", src.Width },
                    { "ImageHeight", src.Height },
                    { "MeanDistance", meanDist },
                    { "AccuracyReport", accuracyReport },
                    { "ThresholdUsed", nativeThreshold },
                    { "InputBitDepth", depthName },
                    { "HasZeroReference", extremeEval.HasZeroReference },
                    { "MaskOccupancy", extremeEval.Occupancy.ToString() }
                };

                var outputData = CreateImageOutput(colorResult, resultData);
                colorResult = null;
                distanceMapWrapper = null;

                return Task.FromResult(OperatorExecutionOutput.Success(outputData));
            }
            catch
            {
                distanceMapWrapper?.Dispose();
                distanceMap?.Dispose();
                colorResult?.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "Distance transform failed");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Distance transform failed: {ex.Message}"));
        }
    }

    private static Mat ComputeDistanceTransform(Mat binary, DistanceTransformParameters parameters)
    {
        var distType = parameters.Metric switch
        {
            DistanceTransformMetric.Manhattan => DistanceTypes.L1,
            DistanceTransformMetric.Chessboard => DistanceTypes.C,
            _ => DistanceTypes.L2
        };

        var distTransformMask = parameters.EffectiveOpenCvMaskSize == 5
            ? DistanceTransformMasks.Mask5
            : DistanceTransformMasks.Mask3;

        var result = new Mat();
        try
        {
            Cv2.DistanceTransform(binary, result, distType, distTransformMask);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static Mat ComputeSignedDistanceTransform(Mat binary, DistanceTransformParameters parameters)
    {
        using var distForeground = ComputeDistanceTransform(binary, parameters);

        using var inverted = new Mat();
        Cv2.BitwiseNot(binary, inverted);
        using var distBackground = ComputeDistanceTransform(inverted, parameters);

        var signedDist = new Mat();
        try
        {
            Cv2.Subtract(distForeground, distBackground, signedDist);
            return signedDist;
        }
        catch
        {
            signedDist.Dispose();
            throw;
        }
    }

    private static Dictionary<string, object> ValidateDistanceAccuracy(
        Mat distanceMap,
        Mat binary,
        DistanceTransformParameters parameters)
    {
        var report = new Dictionary<string, object>
        {
            { "ValidationType", "DistanceTransform" },
            { "DistanceType", parameters.CanonicalDistanceType },
            { "Timestamp", DateTime.UtcNow }
        };

        try
        {
            using var labels = new Mat();
            using var stats = new Mat();
            using var centroids = new Mat();
            Cv2.ConnectedComponentsWithStats(binary, labels, stats, centroids);

            var shapeAnalyses = new List<Dictionary<string, object>>();

            const int StatLeft = 0;
            const int StatTop = 1;
            const int StatWidth = 2;
            const int StatHeight = 3;
            const int StatArea = 4;

            for (var i = 1; i < stats.Rows; i++)
            {
                var area = stats.At<int>(i, StatArea);
                if (area < 100)
                {
                    continue;
                }

                var x = stats.At<int>(i, StatLeft);
                var y = stats.At<int>(i, StatTop);
                var width = stats.At<int>(i, StatWidth);
                var height = stats.At<int>(i, StatHeight);

                using var roi = new Mat(distanceMap, new Rect(x, y, width, height));
                using var roiMask = new Mat(labels, new Rect(x, y, width, height));

                var maxDist = 0.0;
                for (var ry = 0; ry < height; ry++)
                {
                    for (var rx = 0; rx < width; rx++)
                    {
                        if (roiMask.At<int>(ry, rx) == i)
                        {
                            var dist = roi.At<float>(ry, rx);
                            if (dist > maxDist)
                            {
                                maxDist = dist;
                            }
                        }
                    }
                }

                var aspectRatio = (double)width / height;
                var expectedMaxDist = DistanceTransformCore.EstimateExpectedMaxDistance(width, height, parameters.Metric);
                var error = Math.Abs(maxDist - expectedMaxDist);
                var errorRatio = expectedMaxDist > 0 ? error / expectedMaxDist : 0.0;

                shapeAnalyses.Add(new Dictionary<string, object>
                {
                    { "ComponentId", i },
                    { "Area", area },
                    { "BoundingBox", new { X = x, Y = y, Width = width, Height = height } },
                    { "AspectRatio", aspectRatio },
                    { "MaxDistance", maxDist },
                    { "ExpectedMaxDistance", expectedMaxDist },
                    { "Error", error },
                    { "ErrorRatio", errorRatio },
                    { "IsWithinTolerance", errorRatio < 0.01 }
                });
            }

            report["ShapeAnalyses"] = shapeAnalyses;
            report["TotalComponents"] = shapeAnalyses.Count;
            report["ComponentsWithinTolerance"] = shapeAnalyses.Count(s => (bool)s["IsWithinTolerance"]);
            report["AverageError"] = shapeAnalyses.Count > 0 ? shapeAnalyses.Average(s => (double)s["Error"]) : 0.0;
            report["MaxError"] = shapeAnalyses.Count > 0 ? shapeAnalyses.Max(s => (double)s["Error"]) : 0.0;
        }
        catch (Exception ex)
        {
            report["ValidationError"] = ex.Message;
        }

        return report;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return DistanceTransformCore.TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }
}
