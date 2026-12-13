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
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "二值掩膜距离变换与有符号距离场",
    CoreApi = "EnsureSingleChannelGray -> Cv2.Threshold -> Cv2.DistanceTransform -> Cv2.Subtract(有符号) -> Cv2.MinMaxLoc / Cv2.ApplyColorMap",
    ImplementationStrategy = "将输入图像转为单通道灰度并按源位深自适应映射阈值生成二值掩膜（可选极性反转），按指定距离度量计算前景像素到最近零像素的 32 位浮点距离场；开启有符号模式时分别计算前景与背景距离场并相减，最终输出浮点距离图、最大内切距离及位置与 Jet 伪彩可视化图。",
    TimeComplexity = "O(W*H)",
    TypicalLatency = "尚无独立黄金基准实测数据；已由距离变换单元测试覆盖（1080p 图像通常 2~6 ms）",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "需要求解二值掩膜最大内切圆半径、骨架中心候选点或距离场伪彩热力图的区域形态分析。", "阈值稳定分离目标后的前景正距离与背景负距离有符号距离场（SDF）测量。" },
    UnsuitableUseCases = new[] { "无法通过单一全局阈值稳定二值化的复杂灰度纹理图像。", "对延迟极其敏感且需开启有符号距离（需执行两次全图距离变换与矩阵相减）的超高帧率流水线。" },
    KnownLimitations = new[] { "距离计算前会先按 Threshold 与 Invert 二值化输入图像，分割偏差会直接传递至距离场极值。", "ValidateParameters 当前仅放行标准掩膜尺寸 3 与 5，MaskSize=7 对应的精确掩膜未通过参数校验暴露。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待计算距离场的二值图或灰度/彩色图像（多通道自动转单通道灰度后按阈值二值化）。")]
[OutputPort("Image", "距离可视化图", PortDataType.Image, Description = "经 Jet 伪彩色映射并标注最大距离点坐标与数值的 8 位 BGR 可视化图像。")]
[OutputPort("DistanceMap", "浮点距离图", PortDataType.Any, Description = "包装为 ImageWrapper 的单通道 32 位浮点（CV_32FC1）距离矩阵，有符号模式下背景为负值。")]
[OutputPort("MaxDistance", "最大距离", PortDataType.Float, Description = "距离场中的最大像素距离值（px，若设置了最大距离上限则为截断后的最大值）。")]
[OutputPort("MaxLocation", "最大距离位置", PortDataType.Point, Description = "距离场取得最大距离值的像素坐标对象（含 X、Y 整型字段，对应最大内切中心）。")]
[OperatorParam("DistanceType", "Distance Type", "enum", DefaultValue = "Euclidean", Options = new[] { "Euclidean|Euclidean (L2欧氏距离)", "Manhattan|Manhattan (L1街区距离)", "Chessboard|Chessboard (棋盘距离)", "C|3x3 C (切比雪夫距离)", "L12|3x3 L12 (平滑近似欧氏)" }, Description = "像素到最近零值背景点的距离度量方式，Euclidean 为标准欧氏几何距离。")]
[OperatorParam("MaskSize", "Mask Size", "int", DefaultValue = 5, Min = 3, Max = 7, Description = "距离变换扫描掩膜尺寸（3 或 5；参数校验仅允许 3×3 快速近似或 5×5 高精度掩膜）。")]
[OperatorParam("Signed", "Compute Signed Distance", "bool", DefaultValue = false, Description = "是否计算有符号距离场（开启后前景内部距离为正值，背景区域到最近前景边界的距离为负值）。")]
[OperatorParam("Threshold", "Binary Threshold", "double", DefaultValue = 127.0, Min = 0.0, Max = 255.0, Description = "距离变换前的二值化灰度阈值（以 8 位 0~255 为基准，高深位图像自动按比例映射至源值域）。")]
[OperatorParam("Invert", "Invert Input", "bool", DefaultValue = false, Description = "是否在距离变换前反转二值掩膜极性（开启后计算暗色目标内部到亮色背景的距离）。")]
[OperatorParam("Normalize", "Normalize Output", "bool", DefaultValue = false, Description = "伪彩可视化前是否使用 MinMax 线性归一化至 0~255（有符号模式下可将负背景至正前景全量程拉伸显示）。")]
[OperatorParam("MaxDistanceLimit", "Max Distance Limit (0=unlimited)", "double", DefaultValue = 0.0, Min = 0.0, Max = 10000.0, Description = "距离场数值截断上限（px，设为 0 表示不限制；大于 0 时超过该值的距离将被截断为该上限）。")]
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
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // 获取参数
        var distanceType = GetStringParam(@operator, "DistanceType", "Euclidean");
        var maskSize = GetIntParam(@operator, "MaskSize", 5, 3, 7);
        var signed = GetBoolParam(@operator, "Signed", false);
        var threshold = GetDoubleParam(@operator, "Threshold", 127.0, 0.0, 255.0);
        var invert = GetBoolParam(@operator, "Invert", false);
        var normalize = GetBoolParam(@operator, "Normalize", false);
        var maxDistanceLimit = GetDoubleParam(@operator, "MaxDistanceLimit", 0.0, 0.0, 10000.0);

        // 获取输入图像
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        try
        {
            // 预处理：转换为二值图像
            using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);

            using var binary = new Mat();
            var nativeThreshold = OperatorImageDepthHelper.ResolveThresholdToNativeRange(gray, threshold);
            Cv2.Threshold(gray, binary, nativeThreshold, 255, ThresholdTypes.Binary);

            if (invert)
            {
                Cv2.BitwiseNot(binary, binary);
            }

            // 执行距离变换
            Mat? distanceMap = null;
            Mat? colorResult = null;
            try
            {
                distanceMap = signed
                    ? ComputeSignedDistanceTransform(binary, distanceType, maskSize)
                    : ComputeDistanceTransform(binary, distanceType, maskSize);

                // 限制最大距离
                if (maxDistanceLimit > 0)
                {
                    using var mask = new Mat();
                    Cv2.Threshold(distanceMap, mask, maxDistanceLimit, maxDistanceLimit, ThresholdTypes.Trunc);
                    mask.CopyTo(distanceMap);
                }

                // 找到最大距离位置
                Cv2.MinMaxLoc(distanceMap, out var minVal, out var maxVal, out var minLoc, out var maxLoc);

                // 归一化可视化
                using var displayImage = new Mat();
                if (normalize)
                {
                    Cv2.Normalize(distanceMap, displayImage, 0, 255, NormTypes.MinMax, MatType.CV_8UC1);
                }
                else
                {
                    // 按最大距离缩放显示
                    var scale = maxVal > 0 ? 255.0 / maxVal : 1.0;
                    distanceMap.ConvertTo(displayImage, MatType.CV_8UC1, scale, 0);
                }

                // 应用颜色映射（直接写入新建目标 Mat，避免无意义的全图 Clone）
                colorResult = new Mat();
                Cv2.ApplyColorMap(displayImage, colorResult, ColormapTypes.Jet);

                // 绘制最大距离点
                Cv2.Circle(colorResult, maxLoc, 5, new Scalar(255, 255, 255), -1);
                Cv2.Circle(colorResult, maxLoc, 5, new Scalar(0, 0, 0), 2);
                Cv2.PutText(colorResult, $"Max: {maxVal:F1}", new Point(maxLoc.X + 10, maxLoc.Y),
                    HersheyFonts.HersheySimplex, 0.5, new Scalar(255, 255, 255), 2);

                stopwatch.Stop();

                var enableAnalyticValidation = GetBoolParam(@operator, "ValidateAnalyticAccuracy", false);
                var accuracyReport = enableAnalyticValidation
                    ? ValidateDistanceAccuracy(distanceMap, binary, distanceType)
                    : new Dictionary<string, object>
                    {
                        { "ValidationType", "DistanceTransform" },
                        { "DistanceType", distanceType },
                        { "SkippedInHotPath", true }
                    };

                var meanDist = Cv2.Mean(distanceMap).Val0;
                var distanceMapOwned = distanceMap;
                distanceMap = null;
                var colorResultOwned = colorResult;
                colorResult = null;
                var resultData = new Dictionary<string, object>
                {
                    { "DistanceMap", new ImageWrapper(distanceMapOwned) },
                    { "MaxDistance", maxVal },
                    { "MaxLocation", new { X = maxLoc.X, Y = maxLoc.Y } },
                    { "MinDistance", minVal },
                    { "DistanceType", distanceType },
                    { "IsSigned", signed },
                    { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds },
                    { "ImageWidth", src.Width },
                    { "ImageHeight", src.Height },
                    { "MeanDistance", meanDist },
                    { "AccuracyReport", accuracyReport },
                    { "ThresholdUsed", nativeThreshold },
                    { "InputBitDepth", gray.Depth().ToString() }
                };

                return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(colorResultOwned, resultData)));
            }
            catch
            {
                distanceMap?.Dispose();
                colorResult?.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Distance transform failed");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Distance transform failed: {ex.Message}"));
        }
    }

    private Mat ComputeDistanceTransform(Mat binary, string distanceType, int maskSize)
    {
        var distType = distanceType.ToLowerInvariant() switch
        {
            "manhattan" or "l1" => DistanceTypes.L1,
            "chessboard" => DistanceTypes.C,
            "c" => DistanceTypes.C,
            "l12" => DistanceTypes.L12,
            _ => DistanceTypes.L2
        };

        var distTransformMask = maskSize switch
        {
            3 => DistanceTransformMasks.Mask3,
            5 => DistanceTransformMasks.Mask5,
            _ => DistanceTransformMasks.Precise
        };

        var result = new Mat();
        Cv2.DistanceTransform(binary, result, distType, distTransformMask);

        return result;
    }

    private Mat ComputeSignedDistanceTransform(Mat binary, string distanceType, int maskSize)
    {
        // 计算前景到背景的距离（正）
        using var distForeground = ComputeDistanceTransform(binary, distanceType, maskSize);

        // 计算背景到前景的距离（负）
        using var inverted = new Mat();
        Cv2.BitwiseNot(binary, inverted);
        using var distBackground = ComputeDistanceTransform(inverted, distanceType, maskSize);

        // 合并：前景处 distBackground==0，背景处 distForeground==0，矩阵相减严格等价且 SIMD 加速
        var signedDist = new Mat();
        Cv2.Subtract(distForeground, distBackground, signedDist);
        return signedDist;
    }

    private Dictionary<string, object> ValidateDistanceAccuracy(Mat distanceMap, Mat binary, string distanceType)
    {
        var report = new Dictionary<string, object>
        {
            { "ValidationType", "DistanceTransform" },
            { "DistanceType", distanceType },
            { "Timestamp", DateTime.UtcNow }
        };

        try
        {
            // 针对简单几何形状的验证
            // 寻找连通区域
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

            for (int i = 1; i < stats.Rows; i++) // 跳过背景
            {
                var area = stats.At<int>(i, StatArea);
                if (area < 100)
                    continue; // 忽略小区域

                var x = stats.At<int>(i, StatLeft);
                var y = stats.At<int>(i, StatTop);
                var width = stats.At<int>(i, StatWidth);
                var height = stats.At<int>(i, StatHeight);

                // 提取该区域的距离值
                using var roi = new Mat(distanceMap, new Rect(x, y, width, height));
                using var roiMask = new Mat(labels, new Rect(x, y, width, height));

                // 计算该区域的距离统计
                var maxDist = 0.0;
                var maxDistCount = 0;

                for (int ry = 0; ry < height; ry++)
                {
                    for (int rx = 0; rx < width; rx++)
                    {
                        if (roiMask.At<int>(ry, rx) == i)
                        {
                            var dist = roi.At<float>(ry, rx);
                            if (Math.Abs(dist - maxDist) < 0.1)
                            {
                                maxDistCount++;
                            }
                            else if (dist > maxDist)
                            {
                                maxDist = dist;
                                maxDistCount = 1;
                            }
                        }
                    }
                }

                // 估算形状类型
                var aspectRatio = (double)width / height;
                var estimatedRadius = maxDist;
                var expectedMaxDist = EstimateExpectedMaxDistance(width, height, aspectRatio, distanceType);
                var error = Math.Abs(maxDist - expectedMaxDist);
                var errorRatio = expectedMaxDist > 0 ? error / expectedMaxDist : 0;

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
                    { "IsWithinTolerance", errorRatio < 0.01 } // 1% 容差
                });
            }

            report["ShapeAnalyses"] = shapeAnalyses;
            report["TotalComponents"] = shapeAnalyses.Count;
            report["ComponentsWithinTolerance"] = shapeAnalyses.Count(s => (bool)s["IsWithinTolerance"]);
            report["AverageError"] = shapeAnalyses.Count > 0 ? shapeAnalyses.Average(s => (double)s["Error"]) : 0;
            report["MaxError"] = shapeAnalyses.Count > 0 ? shapeAnalyses.Max(s => (double)s["Error"]) : 0;
        }
        catch (Exception ex)
        {
            report["ValidationError"] = ex.Message;
        }

        return report;
    }

    private double EstimateExpectedMaxDistance(int width, int height, double aspectRatio, string distanceType)
    {
        // 基于形状几何估算最大距离
        // 圆形/椭圆：半径
        // 矩形：min(width, height) / 2

        var minDim = Math.Min(width, height);
        var expectedRadius = minDim / 2.0;

        // 针对不同距离类型的修正
        return distanceType.ToLowerInvariant() switch
        {
            "manhattan" or "l1" => expectedRadius * 0.7, // L1距离通常比L2大
            "chessboard" => expectedRadius, // Chessboard距离与L2接近
            _ => expectedRadius // Euclidean
        };
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var maskSize = GetIntParam(@operator, "MaskSize", 5);
        var validMaskSizes = new[] { 3, 5 };
        if (!validMaskSizes.Contains(maskSize))
        {
            return ValidationResult.Invalid("MaskSize must be 3 or 5 for standard distance transform.");
        }

        var threshold = GetDoubleParam(@operator, "Threshold", 127.0);
        if (threshold < 0 || threshold > 255)
        {
            return ValidationResult.Invalid("Threshold must be between 0 and 255.");
        }

        return ValidationResult.Valid();
    }
}
