// PhaseClosureOperator.cs
// 相位解缠绕算子

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "相位解缠绕",
    Description = "对二维包裹相位图执行 Itoh、质量引导或洪泛式解缠绕，并输出解缠相位与不连续区域。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "phase-closure",
    Keywords = new[] { "Phase", "Unwrap", "Interferometry", "Closure", "Wavelength", "Phase Closure", "相位闭合" },
    Version = "1.0.1"
)]
[OperatorImageContractProvider(typeof(PhaseClosureImageContractProvider))]
[AlgorithmInfo(
    Name = "Itoh 行列积分与质量图优先引导二维相位解缠绕",
    CoreApi = "PrepareWrappedPhaseInput(CV_32FC1 包裹相位归一化) -> ItohUnwrap / QualityGuidedUnwrap(PriorityQueue) / FloodFillUnwrap -> DetectDiscontinuities, Cv2.Sobel/ApplyColorMap",
    ImplementationStrategy = "将输入图像归一化并折叠至 (-π, π] 单精度包裹相位图，按配置执行 Itoh 先行后列一维包裹相位差分积分、基于 Sobel 梯度倒数（或外部质量图）的优先队列质量引导扩展、或四邻域广度洪泛解缠（含未访问孤岛补填）；当给定波长大于 0 时换算为物理位移场，并同步输出 2π 跳变不连续掩膜与三联伪彩可视化图像。",
    TimeComplexity = "质量引导模式（quality）为 O(W*H log(W*H))；Itoh 与洪泛（floodfill）模式为 O(W*H)",
    TypicalLatency = "22 个合成 Golden 基准用例实测平均 1.429 ms，最大 4.590 ms",
    SpaceComplexity = "O(W*H)（32 位浮点包裹/解缠相位矩阵、访问标记、优先队列与三联可视化缓冲）",
    SuitableUseCases = new[]
    {
        "相邻像素真实相位步长满足平滑采样条件（|Δφ| < π）的连续二维包裹相位图解缠绕。",
        "光学干涉或条纹投影形貌检测中需同步输出解缠相位（或纳米光程位移）、不连续跳变掩膜与质量评分的场景。"
    },
    UnsuitableUseCases = new[]
    {
        "含高密度散斑噪声且未做前置滤波或无效区掩膜隔离的强残差点包裹相位图（局部相位误差会沿积分路径扩散）。",
        "存在超过 π 的真实陡峭台阶断层或复杂拓扑奇点、必须依赖枝切法（Branch-Cut）或全局最小范数优化的相位场。"
    },
    KnownLimitations = new[]
    {
        "quality 模式在未提供外部 QualityMap 时使用包裹相位局部 Sobel 梯度幅值倒数作为内置质量图。",
        "输出的 Quality 为基于解缠后梯度标准差的平滑稳定性启发式评分，并非经计量标定的相位物理不确定度。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("PhaseImage", "包裹相位图", PortDataType.Image, IsRequired = true, Description = "输入的二维包裹相位图像（8U/16U 自动按 [0, 2π] 线性缩放后折叠至 (-π, π]，32F/64F 直接按弧度折叠至 (-π, π]）。")]
[InputPort("Wavelength", "波长", PortDataType.Float, IsRequired = false, Description = "干涉测量波长（nm，默认 0）；大于 0 时将解缠相位按 Wavelength/(2π) 换算为物理位移量，小于等于 0 时保持弧度（rad）。")]
[InputPort("UnwrapMethod", "解缠绕方法", PortDataType.String, IsRequired = false, Description = "解缠绕算法选择字符串：itoh（行列顺序积分，默认）、quality（质量图优先队列引导）或 floodfill（四邻域洪泛解缠）。")]
[InputPort("QualityMap", "质量图", PortDataType.Image, IsRequired = false, Description = "可选外部像素质量权重图（分辨率须与 PhaseImage 完全一致，值越大优先级越高）；未提供时按局部梯度倒数自动生成。")]
[OutputPort("UnwrappedPhase", "解缠绕相位图", PortDataType.Image, Description = "连续解缠后的单通道 32 位浮点相位图像（CV_32FC1，Wavelength>0 时量纲为 nm，否则为 rad）。")]
[OutputPort("Discontinuities", "相位不连续图", PortDataType.Image, Description = "包裹相位相邻像素跳变幅度超过 0.9π 的条纹不连续边界二值掩膜图（CV_8UC1）。")]
[OutputPort("Quality", "质量评分", PortDataType.Float, Description = "基于解缠相位场 Sobel 梯度幅值标准差计算的平滑稳定性评分（范围 0~1，越接近 1 表示场越平滑）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "横向三联拼接伪彩色可视化图像（依次显示包裹相位 Wrapped、解缠相位 Unwrapped 及不连续掩膜叠加图）。")]
public class PhaseClosureOperator : OperatorBase
{
    private const double TwoPi = 2.0 * Math.PI;

    public override OperatorType OperatorType => OperatorType.PhaseClosure;

    public PhaseClosureOperator(ILogger<PhaseClosureOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "PhaseImage", out var phaseWrapper) || phaseWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PhaseImage required."));
        }

        var sourcePhase = phaseWrapper.GetMat();
        if (sourcePhase.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PhaseImage is empty."));
        }

        var wavelength = GetDouble(inputs, "Wavelength", 0.0);
        var method = GetString(inputs, "UnwrapMethod", "itoh").Trim().ToLowerInvariant();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        using var wrappedPhase = PrepareWrappedPhaseInput(sourcePhase);
        using var qualityMap = TryGetOptionalQualityMap(inputs);
        if (qualityMap != null && (qualityMap.Empty() || qualityMap.Size() != wrappedPhase.Size()))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("QualityMap must match PhaseImage dimensions."));
        }

        Mat unwrappedPhase;
        double quality;

        switch (method)
        {
            case "quality":
                (unwrappedPhase, quality) = QualityGuidedUnwrap(wrappedPhase, qualityMap);
                break;
            case "floodfill":
                (unwrappedPhase, quality) = FloodFillUnwrap(wrappedPhase);
                break;
            case "itoh":
            default:
                (unwrappedPhase, quality) = ItohUnwrap(wrappedPhase);
                break;
        }

        var scaledPhase = wavelength > 0
            ? ConvertPhaseToPhysicalDisplacement(unwrappedPhase, wavelength)
            : unwrappedPhase.Clone();
        unwrappedPhase.Dispose();

        var discontinuities = DetectDiscontinuities(wrappedPhase);
        var visualization = CreateVisualization(wrappedPhase, scaledPhase, discontinuities);

        stopwatch.Stop();
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization, new Dictionary<string, object>
        {
            { "UnwrappedPhase", new ImageWrapper(scaledPhase) },
            { "Discontinuities", new ImageWrapper(discontinuities) },
            { "Quality", quality },
            { "Wavelength", wavelength },
            { "Method", method },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        })));
    }

    private static Mat PrepareWrappedPhaseInput(Mat source)
    {
        using var gray = source.Channels() == 1
            ? source.Clone()
            : source.CvtColor(ColorConversionCodes.BGR2GRAY);

        using var phase32 = new Mat();
        var depth = gray.Depth();
        var scale = depth switch
        {
            MatType.CV_8U => TwoPi / 255.0,
            MatType.CV_16U => TwoPi / 65535.0,
            MatType.CV_32F => 1.0,
            MatType.CV_64F => 1.0,
            _ => 1.0
        };

        gray.ConvertTo(phase32, MatType.CV_32FC1, scale);
        var wrapped = new Mat(phase32.Size(), MatType.CV_32FC1);
        for (var y = 0; y < phase32.Rows; y++)
        {
            for (var x = 0; x < phase32.Cols; x++)
            {
                wrapped.Set(y, x, WrapToPi(phase32.At<float>(y, x)));
            }
        }

        return wrapped;
    }

    private Mat? TryGetOptionalQualityMap(Dictionary<string, object>? inputs)
    {
        if (!TryGetInputImage(inputs, "QualityMap", out var qualityWrapper) || qualityWrapper == null)
        {
            return null;
        }

        using var gray = qualityWrapper.GetMat().Channels() == 1
            ? qualityWrapper.GetMat().Clone()
            : qualityWrapper.GetMat().CvtColor(ColorConversionCodes.BGR2GRAY);

        var quality = new Mat();
        gray.ConvertTo(quality, MatType.CV_32FC1);
        return quality;
    }

    private static (Mat unwrapped, double quality) ItohUnwrap(Mat wrapped)
    {
        var unwrapped = wrapped.Clone();

        for (var y = 0; y < wrapped.Rows; y++)
        {
            var running = wrapped.At<float>(y, 0);
            unwrapped.Set(y, 0, running);
            for (var x = 1; x < wrapped.Cols; x++)
            {
                var currentWrapped = wrapped.At<float>(y, x);
                running += WrappedDifference(currentWrapped, wrapped.At<float>(y, x - 1));
                unwrapped.Set(y, x, running);
            }
        }

        for (var x = 0; x < wrapped.Cols; x++)
        {
            var running = unwrapped.At<float>(0, x);
            for (var y = 1; y < wrapped.Rows; y++)
            {
                var currentUnwrapped = unwrapped.At<float>(y, x);
                running += WrappedDifference(currentUnwrapped, unwrapped.At<float>(y - 1, x));
                unwrapped.Set(y, x, running);
            }
        }

        return (unwrapped, CalculateQuality(unwrapped));
    }

    private static (Mat unwrapped, double quality) QualityGuidedUnwrap(Mat wrapped, Mat? externalQualityMap)
    {
        using var quality = externalQualityMap?.Clone() ?? BuildQualityMap(wrapped);
        var unwrapped = new Mat(wrapped.Size(), MatType.CV_32FC1, Scalar.All(float.NaN));
        var visited = new bool[wrapped.Rows, wrapped.Cols];
        var queue = new PriorityQueue<Point, float>();

        Cv2.MinMaxLoc(quality, out _, out _, out _, out var seed);
        unwrapped.Set(seed.Y, seed.X, wrapped.At<float>(seed.Y, seed.X));
        visited[seed.Y, seed.X] = true;
        queue.Enqueue(seed, -quality.At<float>(seed.Y, seed.X));

        ProcessUnwrapQueue(wrapped, quality, unwrapped, visited, queue, usePriority: true);
        FillRemainingIslands(wrapped, quality, unwrapped, visited, usePriority: true);

        return (unwrapped, CalculateQuality(unwrapped));
    }

    private static (Mat unwrapped, double quality) FloodFillUnwrap(Mat wrapped)
    {
        using var quality = BuildQualityMap(wrapped);
        var unwrapped = new Mat(wrapped.Size(), MatType.CV_32FC1, Scalar.All(float.NaN));
        var visited = new bool[wrapped.Rows, wrapped.Cols];
        var queue = new PriorityQueue<Point, float>();

        var seed = new Point(0, 0);
        unwrapped.Set(seed.Y, seed.X, wrapped.At<float>(seed.Y, seed.X));
        visited[seed.Y, seed.X] = true;
        queue.Enqueue(seed, 0f);

        ProcessUnwrapQueue(wrapped, quality, unwrapped, visited, queue, usePriority: false);
        FillRemainingIslands(wrapped, quality, unwrapped, visited, usePriority: false);

        return (unwrapped, CalculateQuality(unwrapped));
    }

    private static void FillRemainingIslands(Mat wrapped, Mat quality, Mat unwrapped, bool[,] visited, bool usePriority)
    {
        for (var y = 0; y < wrapped.Rows; y++)
        {
            for (var x = 0; x < wrapped.Cols; x++)
            {
                if (visited[y, x])
                {
                    continue;
                }

                var queue = new PriorityQueue<Point, float>();
                unwrapped.Set(y, x, wrapped.At<float>(y, x));
                visited[y, x] = true;
                queue.Enqueue(new Point(x, y), usePriority ? -quality.At<float>(y, x) : 0f);
                ProcessUnwrapQueue(wrapped, quality, unwrapped, visited, queue, usePriority);
            }
        }
    }

    private static void ProcessUnwrapQueue(
        Mat wrapped,
        Mat quality,
        Mat unwrapped,
        bool[,] visited,
        PriorityQueue<Point, float> queue,
        bool usePriority)
    {
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var currentWrapped = wrapped.At<float>(current.Y, current.X);
            var currentUnwrapped = unwrapped.At<float>(current.Y, current.X);

            foreach (var neighbor in EnumerateNeighbors(current, wrapped.Size()))
            {
                if (visited[neighbor.Y, neighbor.X])
                {
                    continue;
                }

                var neighborWrapped = wrapped.At<float>(neighbor.Y, neighbor.X);
                var delta = WrappedDifference(neighborWrapped, currentWrapped);
                unwrapped.Set(neighbor.Y, neighbor.X, currentUnwrapped + delta);
                visited[neighbor.Y, neighbor.X] = true;
                queue.Enqueue(neighbor, usePriority ? -quality.At<float>(neighbor.Y, neighbor.X) : 0f);
            }
        }
    }

    private static IEnumerable<Point> EnumerateNeighbors(Point point, Size size)
    {
        var offsets = new[]
        {
            new Point(-1, 0),
            new Point(1, 0),
            new Point(0, -1),
            new Point(0, 1)
        };

        foreach (var offset in offsets)
        {
            var nx = point.X + offset.X;
            var ny = point.Y + offset.Y;
            if (nx >= 0 && nx < size.Width && ny >= 0 && ny < size.Height)
            {
                yield return new Point(nx, ny);
            }
        }
    }

    private static Mat BuildQualityMap(Mat wrapped)
    {
        using var dx = new Mat();
        using var dy = new Mat();
        using var magnitude = new Mat();

        Cv2.Sobel(wrapped, dx, MatType.CV_32FC1, 1, 0, 3);
        Cv2.Sobel(wrapped, dy, MatType.CV_32FC1, 0, 1, 3);
        Cv2.Magnitude(dx, dy, magnitude);

        var quality = new Mat();
        Cv2.Add(magnitude, Scalar.All(1.0), quality);
        Cv2.Divide(1.0, quality, quality);
        return quality;
    }

    private static float WrappedDifference(float current, float reference)
    {
        return WrapToPi(current - reference);
    }

    private static float WrapToPi(double value)
    {
        return (float)Math.Atan2(Math.Sin(value), Math.Cos(value));
    }

    private static Mat ConvertPhaseToPhysicalDisplacement(Mat phase, double wavelength)
    {
        var scaled = new Mat();
        phase.ConvertTo(scaled, MatType.CV_32FC1, wavelength / TwoPi);
        return scaled;
    }

    private static Mat DetectDiscontinuities(Mat wrapped)
    {
        var discontinuities = new Mat(wrapped.Size(), MatType.CV_8UC1, Scalar.Black);

        for (var y = 1; y < wrapped.Rows; y++)
        {
            for (var x = 1; x < wrapped.Cols; x++)
            {
                var current = wrapped.At<float>(y, x);
                var left = wrapped.At<float>(y, x - 1);
                var top = wrapped.At<float>(y - 1, x);

                var diffLeft = Math.Abs(WrappedDifference(current, left));
                var diffTop = Math.Abs(WrappedDifference(current, top));
                if (diffLeft > Math.PI * 0.9 || diffTop > Math.PI * 0.9)
                {
                    discontinuities.Set(y, x, (byte)255);
                }
            }
        }

        return discontinuities;
    }

    private static double CalculateQuality(Mat unwrapped)
    {
        using var dx = new Mat();
        using var dy = new Mat();
        using var magnitude = new Mat();

        Cv2.Sobel(unwrapped, dx, MatType.CV_32FC1, 1, 0, 3);
        Cv2.Sobel(unwrapped, dy, MatType.CV_32FC1, 0, 1, 3);
        Cv2.Magnitude(dx, dy, magnitude);
        Cv2.MeanStdDev(magnitude, out _, out var stddev);

        var quality = 1.0 / (1.0 + Math.Max(0.0, stddev.Val0));
        return double.IsFinite(quality) ? quality : 0.0;
    }

    private static Mat CreateVisualization(Mat wrapped, Mat unwrapped, Mat discontinuities)
    {
        using var wrappedVis = NormalizeForDisplay(wrapped);
        using var unwrappedVis = NormalizeForDisplay(unwrapped);
        using var discontinuityColor = new Mat();

        Cv2.CvtColor(discontinuities, discontinuityColor, ColorConversionCodes.GRAY2BGR);

        var combined = new Mat(wrapped.Rows, wrapped.Cols * 3, MatType.CV_8UC3, Scalar.Black);
        using (var roi0 = new Mat(combined, new Rect(0, 0, wrapped.Cols, wrapped.Rows)))
        {
            wrappedVis.CopyTo(roi0);
        }

        using (var roi1 = new Mat(combined, new Rect(wrapped.Cols, 0, wrapped.Cols, wrapped.Rows)))
        {
            unwrappedVis.CopyTo(roi1);
        }

        using (var roi2 = new Mat(combined, new Rect(wrapped.Cols * 2, 0, wrapped.Cols, wrapped.Rows)))
        {
            Cv2.AddWeighted(unwrappedVis, 0.7, discontinuityColor, 0.5, 0, roi2);
        }

        Cv2.PutText(combined, "Wrapped", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
        Cv2.PutText(combined, "Unwrapped", new Point(wrapped.Cols + 10, 30), HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
        Cv2.PutText(combined, "Discontinuities", new Point((wrapped.Cols * 2) + 10, 30), HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
        return combined;
    }

    private static Mat NormalizeForDisplay(Mat source)
    {
        using var normalized = new Mat();
        Cv2.Normalize(source, normalized, 0, 255, NormTypes.MinMax);
        normalized.ConvertTo(normalized, MatType.CV_8UC1);

        var colored = new Mat();
        Cv2.ApplyColorMap(normalized, colored, ColormapTypes.Jet);
        return colored;
    }

    private static double GetDouble(Dictionary<string, object>? inputs, string key, double defaultValue) =>
        inputs?.TryGetValue(key, out var value) == true ? Convert.ToDouble(value) : defaultValue;

    private static string GetString(Dictionary<string, object>? inputs, string key, string defaultValue) =>
        inputs?.TryGetValue(key, out var value) == true ? value?.ToString() ?? defaultValue : defaultValue;

    public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
}
