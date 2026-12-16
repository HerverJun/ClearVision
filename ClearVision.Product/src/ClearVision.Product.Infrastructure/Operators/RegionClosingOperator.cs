// RegionClosingOperator.cs
// 区域闭运算算子 - 先膨胀后腐蚀，用于填充小孔洞
// 对标 Halcon: closing_region

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "区域闭运算",
    Description = "执行闭运算（先膨胀后腐蚀），用于填补小孔洞并连接相近区域。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "region-closing",
    Keywords = new[] { "Region", "Closing", "Morphology", "HoleFilling", "Connect" },
    Version = "1.0.2"
)]
[AlgorithmInfo(
    Name = "游程编码区域形态学闭运算",
    CoreApi = "MorphologyKernel.GetOffsets -> Dilate -> Erode -> Region.MergeAdjacentRuns",
    ImplementationStrategy = "基于同一离散结构元素（矩形、椭圆或十字形）对输入 RLE 区域先执行一次点集偏移膨胀，再对膨胀结果执行一次全邻域包含性腐蚀并合并相邻游程，从而填补细小孔洞并桥接邻近断裂区域。",
    TimeComplexity = "O(P*K + P'*K*log Rrow)（P、P' 为膨胀前后像素数，K 为核点数，Rrow 为单行游程数）",
    TypicalLatency = "100 组合成黄金基准样本实测平均 0.963 ms，最大 32.974 ms",
    SpaceComplexity = "O(P + P' + K)",
    SuitableUseCases = new[] { "填补前景区域内部的细小孔洞、弥合狭窄断裂缝隙，在几何测量前稳定破碎的前景目标区域。" },
    UnsuitableUseCases = new[] { "间距小于结构元素尺寸但必须严格保持独立分离的相邻多个目标区域。" },
    KnownLimitations = new[] { "当相邻连通分量之间的间隙小于结构元素跨度时，闭运算会将其桥接合并为同一区域。", "单次调用仅执行一轮先膨胀后腐蚀；若需多轮重复闭运算需在流程中串联或增大核尺寸。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Region", "输入区域", PortDataType.Region, IsRequired = true, Description = "区域闭运算的主输入，必须是 Region/像素区域；Image 或 Contour 不能直接替代。")]
[InputPort("Image", "参考图像（可选）", PortDataType.Image, IsRequired = false, Description = "仅用于参考图和结果可视化，不参与区域闭运算计算，也不是主输入。")]
[OutputPort("Region", "闭运算后区域", PortDataType.Region, Description = "闭运算得到的 Region/像素区域。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "在参考图或区域底图上绘制的预览结果。")]
[OutputPort("Area", "闭运算后面积", PortDataType.Integer, Description = "闭运算后输出 Region 包含的前景像素总面积（像素²）。")]
[OperatorParam("KernelShape", "Structuring Element Shape", "enum", DefaultValue = "Rectangle", Options = new[] { "Rectangle|矩形", "Ellipse|椭圆形", "Cross|十字形" }, Description = "离散结构元素的几何形状：矩形适合平直缝隙弥合，椭圆形适合各向同性平滑孔洞填充，十字形仅扩展正交方向。")]
[OperatorParam("KernelWidth", "Kernel Width", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "结构元素的水平宽度（1~99 px），决定水平方向可桥接的最大缝隙跨度。")]
[OperatorParam("KernelHeight", "Kernel Height", "int", DefaultValue = 3, Min = 1, Max = 99, Description = "结构元素的垂直高度（1~99 px），决定垂直方向可填补的最大孔洞或裂隙高度。")]
public class RegionClosingOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RegionClosing;

    public RegionClosingOperator(ILogger<RegionClosingOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        var kernelShape = GetStringParam(@operator, "KernelShape", "Rectangle");
        var kernelWidth = GetIntParam(@operator, "KernelWidth", 3, 1, 99);
        var kernelHeight = GetIntParam(@operator, "KernelHeight", 3, 1, 99);

        if (!TryGetInputRegion(inputs, "Region", out var region) || region == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("当前缺少 Region；Image/Contour 不能直接替代；请使用 BinaryImageToRegion 或区域生成算子。"));

        if (region.IsEmpty)
            return Task.FromResult(CreateEmptyOutput());

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var shape = kernelShape.ToLowerInvariant() switch { "ellipse" => MorphologyKernelShape.Ellipse, "cross" => MorphologyKernelShape.Cross, _ => MorphologyKernelShape.Rectangle };
        var kernel = new MorphologyKernel(shape, kernelWidth, kernelHeight);

        // 闭运算 = 先膨胀后腐蚀
        var dilated = Dilate(region, kernel);
        var closed = Erode(dilated, kernel);

        stopwatch.Stop();

        Mat visualization = TryGetInputImage(inputs, "Image", out var img) && img != null
            ? CreateVisualization(img.GetMat(), region, closed)
            : CreateRegionVisualization(region, closed);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization, new Dictionary<string, object>
        {
            { "Region", closed },
            { "OriginalArea", region.Area },
            { "Area", closed.Area },
            { "AreaChange", closed.Area - region.Area },
            { "Kernel", new { Shape = kernelShape, Width = kernelWidth, Height = kernelHeight } },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        })));
    }

    private Region Dilate(Region region, MorphologyKernel kernel)
    {
        var offsets = kernel.GetOffsets().ToList();
        if (offsets.Count == 0)
            return region;

        var expanded = new HashSet<(int x, int y)>();
        foreach (var run in region.RunLengths)
            for (int x = run.StartX; x <= run.EndX; x++)
                foreach (var (dx, dy) in offsets)
                    expanded.Add((x + dx, run.Y + dy));

        return PointsToRuns(expanded);
    }

    private Region Erode(Region region, MorphologyKernel kernel)
    {
        var offsets = kernel.GetOffsets().ToList();
        if (offsets.Count == 0)
            return region;

        var resultRuns = new List<RunLength>();
        foreach (var run in region.RunLengths)
        {
            int y = run.Y;
            for (int x = run.StartX; x <= run.EndX; x++)
            {
                bool allInside = offsets.All(off => region.ContainsPoint(x + off.dx, y + off.dy));
                if (allInside)
                {
                    int startX = x;
                    while (x <= run.EndX && offsets.All(off => region.ContainsPoint(x + 1 + off.dx, y + off.dy)))
                        x++;
                    resultRuns.Add(new RunLength(y, startX, x));
                }
            }
        }
        return new Region(resultRuns).MergeAdjacentRuns();
    }

    private Region PointsToRuns(HashSet<(int x, int y)> points)
    {
        if (points.Count == 0)
            return new Region();
        var runs = new List<RunLength>();
        foreach (var group in points.GroupBy(p => p.Item2).OrderBy(g => g.Key))
        {
            var xs = group.Select(p => p.Item1).OrderBy(x => x).ToList();
            int start = xs[0], prev = start;
            for (int i = 1; i < xs.Count; i++)
            {
                if (xs[i] > prev + 1)
                { runs.Add(new RunLength(group.Key, start, prev)); start = xs[i]; }
                prev = xs[i];
            }
            runs.Add(new RunLength(group.Key, start, prev));
        }
        return new Region(runs);
    }

    private bool TryGetInputRegion(Dictionary<string, object>? inputs, string key, out Region? region)
    {
        region = null;
        if (inputs?.TryGetValue(key, out var val) == true && val is Region r)
        { region = r; return true; }
        return false;
    }

    private Mat CreateVisualization(Mat bg, Region orig, Region closed)
    {
        var res = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(bg);
        using var mat = closed.ToMat();
        var bbox = closed.BoundingBox;
        var roi = new Rect(bbox.X, bbox.Y, mat.Width, mat.Height);
        if (roi.X >= 0 && roi.Y >= 0 && roi.Right <= res.Width && roi.Bottom <= res.Height)
        {
            using var c = new Mat(mat.Size(), MatType.CV_8UC3, new Scalar(0, 255, 0));
            Cv2.BitwiseAnd(c, c, c, mat);
            Cv2.AddWeighted(res[roi], 0.7, c, 0.5, 0, res[roi]);
        }
        Cv2.PutText(res, $"Closing: {orig.Area} -> {closed.Area}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
        return res;
    }

    private Mat CreateRegionVisualization(Region orig, Region closed)
    {
        var bbox = orig.BoundingBox;
        int pad = 20, w = Math.Max(400, bbox.Width + pad * 2), h = Math.Max(300, bbox.Height + pad * 2);
        var mat = new Mat(h, w, MatType.CV_8UC3, Scalar.Black);
        using var cmat = closed.ToMat();
        var cbbox = closed.BoundingBox;
        var croi = new Rect(cbbox.X - bbox.X + pad, cbbox.Y - bbox.Y + pad, cmat.Width, cmat.Height);
        if (croi.X >= 0 && croi.Y >= 0 && croi.Right <= w && croi.Bottom <= h)
        {
            using var c = new Mat(cmat.Size(), MatType.CV_8UC3, new Scalar(0, 255, 0));
            Cv2.BitwiseAnd(c, c, c, cmat);
            c.CopyTo(mat[croi], cmat);
        }
        Cv2.PutText(mat, $"Original: {orig.Area}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, new Scalar(255, 255, 255), 2);
        Cv2.PutText(mat, $"Closed: {closed.Area}", new Point(10, 60), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
        return mat;
    }

    private OperatorExecutionOutput CreateEmptyOutput()
    {
        var m = new Mat(300, 400, MatType.CV_8UC3, Scalar.Black);
        Cv2.PutText(m, "Empty Region", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);
        return OperatorExecutionOutput.Success(CreateImageOutput(m, new Dictionary<string, object>
        {
            { "Region", new Region() },
            { "Area", 0 },
            { "Message", "Input region is empty" }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var kw = GetIntParam(@operator, "KernelWidth", 3);
        var kh = GetIntParam(@operator, "KernelHeight", 3);
        var kernelShape = GetStringParam(@operator, "KernelShape", "Rectangle");
        if (kw < 1 || kw > 99)
            return ValidationResult.Invalid("KernelWidth 1-99.");
        if (kh < 1 || kh > 99)
            return ValidationResult.Invalid("KernelHeight 1-99.");
        var validShapes = new[] { "Rectangle", "Ellipse", "Cross" };
        if (!validShapes.Contains(kernelShape, StringComparer.OrdinalIgnoreCase))
            return ValidationResult.Invalid($"KernelShape must be one of: {string.Join(", ", validShapes)}");
        return ValidationResult.Valid();
    }
}
