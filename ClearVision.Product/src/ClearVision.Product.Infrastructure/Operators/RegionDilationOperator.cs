// RegionDilationOperator.cs
// 区域膨胀算子 - 基于游程编码的区域级形态学膨胀
// 对标 Halcon: dilation_region
// 作者：AI Assistant

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 区域膨胀算子 - 基于游程编码的区域级形态学膨胀
/// 对标 Halcon dilation_region
/// </summary>
[OperatorMeta(
    DisplayName = "区域膨胀",
    Description = "使用指定结构元素对区域执行膨胀（基于区域的形态学）。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "region-dilation",
    Keywords = new[] { "Region", "Dilation", "Morphology", "Expand", "Grow", "RLE" },
    Version = "1.0.2"
)]
[AlgorithmInfo(
    Name = "游程编码区域形态学膨胀",
    CoreApi = "MorphologyKernel.GetOffsets -> HashSet 扩展点集去重 -> PointsToRuns",
    ImplementationStrategy = "在每次迭代中将离散结构元素的所有偏移量叠加到当前区域的每个像素坐标上，利用哈希集合去重后按行排序合并连续水平坐标，重新编码为 RLE Region。",
    TimeComplexity = "O(I*P*K + P' log P')（I 为迭代次数，P、P' 为膨胀前后像素数，K 为核偏移点数）",
    TypicalLatency = "100 组合成黄金基准样本实测平均 0.536 ms，最大 6.379 ms",
    SpaceComplexity = "O(P' + K)",
    SuitableUseCases = new[] { "外扩前景缺陷或屏蔽掩膜边界、在布尔运算前弥合细微间隙，以及为检测 ROI 增加像素级安全容差边距。" },
    UnsuitableUseCases = new[] { "要求膨胀结果自动裁剪在原图像边界内且下游无显式边界交集裁剪的流程。", "大面积实心区域配合超大核与高迭代次数的重负载场景（点集哈希展开开销高于全图矩阵膨胀）。" },
    KnownLimitations = new[] { "基于无界坐标集合设计，靠近图像边缘的区域膨胀后可能产生负坐标或超出原图宽高的游程。", "结构元素为矩形、椭圆、十字形的离散栅格化近似，多次迭代椭圆核会产生多边形化效应。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Region", "输入区域", PortDataType.Region, IsRequired = true, Description = "区域膨胀的主输入，必须是 Region/像素区域；Image 或 Contour 不能直接替代。")]
[InputPort("Image", "参考图像（可选）", PortDataType.Image, IsRequired = false, Description = "仅用于参考图和结果可视化，不参与区域膨胀计算，也不是主输入。")]
[OutputPort("Region", "膨胀后区域", PortDataType.Region, Description = "膨胀运算得到的 Region/像素区域。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "在参考图或区域底图上绘制的预览结果。")]
[OutputPort("Area", "膨胀后面积", PortDataType.Integer, Description = "膨胀运算后输出 Region 包含的前景像素总面积（像素²）。")]
[OperatorParam("KernelShape", "Structuring Element Shape", "enum", DefaultValue = "Rectangle", Options = new[] { "Rectangle|矩形", "Ellipse|椭圆形", "Cross|十字形" }, Description = "离散结构元素的几何形状：矩形沿外接框扩张，椭圆形按近似圆弧均匀外扩，十字形仅向四邻域方向生长。")]
[OperatorParam("KernelWidth", "Kernel Width", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "单次膨胀结构元素的水平宽度（1~99 px），决定左右方向的外扩跨度。")]
[OperatorParam("KernelHeight", "Kernel Height", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "单次膨胀结构元素的垂直高度（1~99 px），决定上下方向的外扩跨度。")]
[OperatorParam("Iterations", "Iterations", "int", DefaultValue = 1, Min = 1, Max = 100, Description = "区域膨胀的连续重复迭代次数（1~100 次），总外扩半径随迭代次数线性累加。")]
public class RegionDilationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RegionDilation;

    public RegionDilationOperator(ILogger<RegionDilationOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var kernelShape = GetStringParam(@operator, "KernelShape", "Rectangle");
        var kernelWidth = GetIntParam(@operator, "KernelWidth", 3, 1, 99);
        var kernelHeight = GetIntParam(@operator, "KernelHeight", 3, 1, 99);
        var iterations = GetIntParam(@operator, "Iterations", 1, 1, 100);

        // 获取输入区域
        if (!TryGetInputRegion(inputs, "Region", out var region) || region == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("当前缺少 Region；Image/Contour 不能直接替代；请使用 BinaryImageToRegion 或区域生成算子。"));
        }

        if (region.IsEmpty)
        {
            return Task.FromResult(CreateEmptyOutput());
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // 创建形态学核
        var shape = kernelShape.ToLowerInvariant() switch
        {
            "ellipse" => MorphologyKernelShape.Ellipse,
            "cross" => MorphologyKernelShape.Cross,
            _ => MorphologyKernelShape.Rectangle
        };
        var kernel = new MorphologyKernel(shape, kernelWidth, kernelHeight);

        // 执行膨胀
        var dilatedRegion = DilateRegion(region, kernel, iterations);

        stopwatch.Stop();

        // 创建可视化图像
        Mat visualization;
        if (TryGetInputImage(inputs, "Image", out var imageWrapper) && imageWrapper != null)
        {
            visualization = CreateVisualization(imageWrapper.GetMat(), region, dilatedRegion);
        }
        else
        {
            visualization = CreateRegionVisualization(region, dilatedRegion);
        }

        var resultData = new Dictionary<string, object>
        {
            { "Region", dilatedRegion },
            { "OriginalArea", region.Area },
            { "Area", dilatedRegion.Area },
            { "AreaIncrease", dilatedRegion.Area - region.Area },
            { "IncreaseRatio", region.Area > 0 ? (double)(dilatedRegion.Area - region.Area) / region.Area : 0 },
            { "Iterations", iterations },
            { "Kernel", new { Shape = kernelShape, Width = kernelWidth, Height = kernelHeight } },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization, resultData)));
    }

    private Region DilateRegion(Region region, MorphologyKernel kernel, int iterations)
    {
        var current = region;

        for (int i = 0; i < iterations; i++)
        {
            current = DilateOnce(current, kernel);
        }

        return current;
    }

    private Region DilateOnce(Region region, MorphologyKernel kernel)
    {
        if (region.IsEmpty)
            return new Region();

        // 获取核的偏移量
        var offsets = kernel.GetOffsets().ToList();
        if (offsets.Count == 0)
            return region;

        // 对于膨胀，点在结果中当且仅当核与原区域有交集
        // 即：存在某个偏移量 (dx, dy)，使得点 (x+dx, y+dy) 在原区域中

        var expandedRuns = new HashSet<(int x, int y)>();

        foreach (var run in region.RunLengths)
        {
            int y = run.Y;

            for (int x = run.StartX; x <= run.EndX; x++)
            {
                // 对于区域内的每个点，将其邻域（由核定义）加入结果
                foreach (var (dx, dy) in offsets)
                {
                    expandedRuns.Add((x + dx, y + dy));
                }
            }
        }

        // 将点集转换为游程编码
        return PointsToRuns(expandedRuns);
    }

    private Region PointsToRuns(HashSet<(int x, int y)> points)
    {
        if (points.Count == 0)
            return new Region();

        // 按Y坐标分组
        var byY = points.GroupBy(p => p.y).OrderBy(g => g.Key);
        var runs = new List<RunLength>();

        foreach (var group in byY)
        {
            int y = group.Key;
            var xCoords = group.Select(p => p.x).OrderBy(x => x).ToList();

            // 合并连续的X坐标
            int startX = xCoords[0];
            int prevX = startX;

            for (int i = 1; i < xCoords.Count; i++)
            {
                if (xCoords[i] > prevX + 1)
                {
                    // 不连续，结束当前游程
                    runs.Add(new RunLength(y, startX, prevX));
                    startX = xCoords[i];
                }
                prevX = xCoords[i];
            }

            // 添加最后一个游程
            runs.Add(new RunLength(y, startX, prevX));
        }

        return new Region(runs);
    }

    private bool TryGetInputRegion(Dictionary<string, object>? inputs, string key, out Region? region)
    {
        region = null;
        if (inputs == null)
            return false;

        if (inputs.TryGetValue(key, out var value) && value is Region r)
        {
            region = r;
            return true;
        }

        return false;
    }

    private Mat CreateVisualization(Mat background, Region original, Region dilated)
    {
        var result = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(background);

        // 绘制膨胀后区域轮廓（半透明红色）
        using var dilatedMat = dilated.ToMat();
        var dilatedBbox = dilated.BoundingBox;
        var dilatedRoi = new Rect(dilatedBbox.X, dilatedBbox.Y, dilatedMat.Width, dilatedMat.Height);

        if (dilatedRoi.X >= 0 && dilatedRoi.Y >= 0 && dilatedRoi.Right <= result.Width && dilatedRoi.Bottom <= result.Height)
        {
            using var colorMat = new Mat(dilatedMat.Size(), MatType.CV_8UC3, new Scalar(0, 0, 255));
            Cv2.BitwiseAnd(colorMat, colorMat, colorMat, dilatedMat);
            Cv2.AddWeighted(result[dilatedRoi], 0.7, colorMat, 0.3, 0, result[dilatedRoi]);
        }

        // 绘制原始区域（绿色）
        using var originalMat = original.ToMat();
        var originalBbox = original.BoundingBox;
        var originalRoi = new Rect(originalBbox.X, originalBbox.Y, originalMat.Width, originalMat.Height);

        if (originalRoi.X >= 0 && originalRoi.Y >= 0 && originalRoi.Right <= result.Width && originalRoi.Bottom <= result.Height)
        {
            using var colorMat = new Mat(originalMat.Size(), MatType.CV_8UC3, new Scalar(0, 255, 0));
            Cv2.BitwiseAnd(colorMat, colorMat, colorMat, originalMat);
            Cv2.AddWeighted(result[originalRoi], 0.7, colorMat, 0.5, 0, result[originalRoi]);
        }

        // 添加信息文本
        Cv2.PutText(result, $"Dilation: {original.Area} -> {dilated.Area}", new Point(10, 30),
            HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);

        return result;
    }

    private Mat CreateRegionVisualization(Region original, Region dilated)
    {
        var bbox = dilated.BoundingBox;
        int pad = 20;
        int width = Math.Max(400, bbox.Width + pad * 2);
        int height = Math.Max(300, bbox.Height + pad * 2);

        var mat = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);

        // 绘制膨胀后区域轮廓（红色填充）
        using var dilatedMat = dilated.ToMat();
        var dilatedBbox = dilated.BoundingBox;
        var dilatedRoi = new Rect(dilatedBbox.X - bbox.X + pad, dilatedBbox.Y - bbox.Y + pad,
            dilatedMat.Width, dilatedMat.Height);

        if (dilatedRoi.X >= 0 && dilatedRoi.Y >= 0 && dilatedRoi.Right <= width && dilatedRoi.Bottom <= height)
        {
            using var colorMat = new Mat(dilatedMat.Size(), MatType.CV_8UC3, new Scalar(0, 0, 255));
            Cv2.BitwiseAnd(colorMat, colorMat, colorMat, dilatedMat);
            colorMat.CopyTo(mat[dilatedRoi], dilatedMat);
        }

        // 绘制原始区域轮廓（绿色边框）
        var originalPoints = original.GetContourPoints();
        if (originalPoints.Count > 0)
        {
            var shiftedPoints = originalPoints.Select(p => new Point(p.X - bbox.X + pad, p.Y - bbox.Y + pad)).ToArray();
            Cv2.Polylines(mat, new[] { shiftedPoints }, true, new Scalar(0, 255, 0), 2);
        }

        // 添加信息文本
        Cv2.PutText(mat, $"Original Area: {original.Area}", new Point(10, 30),
            HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
        Cv2.PutText(mat, $"Dilated Area: {dilated.Area}", new Point(10, 60),
            HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 0, 255), 2);

        return mat;
    }

    private OperatorExecutionOutput CreateEmptyOutput()
    {
        var mat = new Mat(300, 400, MatType.CV_8UC3, Scalar.Black);
        Cv2.PutText(mat, "Empty Region", new Point(10, 30),
            HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);

        return OperatorExecutionOutput.Success(CreateImageOutput(mat, new Dictionary<string, object>
        {
            { "Region", new Region() },
            { "Area", 0 },
            { "Message", "Input region is empty" }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var kernelWidth = GetIntParam(@operator, "KernelWidth", 3);
        var kernelHeight = GetIntParam(@operator, "KernelHeight", 3);
        var iterations = GetIntParam(@operator, "Iterations", 1);

        if (kernelWidth < 1 || kernelWidth > 99)
            return ValidationResult.Invalid("KernelWidth must be between 1 and 99.");

        if (kernelHeight < 1 || kernelHeight > 99)
            return ValidationResult.Invalid("KernelHeight must be between 1 and 99.");

        if (iterations < 1 || iterations > 100)
            return ValidationResult.Invalid("Iterations must be between 1 and 100.");

        var kernelShape = GetStringParam(@operator, "KernelShape", "Rectangle");
        var validShapes = new[] { "Rectangle", "Ellipse", "Cross" };
        if (!validShapes.Contains(kernelShape, StringComparer.OrdinalIgnoreCase))
            return ValidationResult.Invalid($"KernelShape must be one of: {string.Join(", ", validShapes)}");

        return ValidationResult.Valid();
    }
}
