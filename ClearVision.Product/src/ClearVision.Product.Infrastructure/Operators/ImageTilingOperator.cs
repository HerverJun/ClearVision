// ImageTilingOperator.cs
// 图像切片算子
// 将图像按网格切分为多个子图块输出
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "图像切片",
    Description = "将图像切分为可选重叠的分块区域。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "tile",
    Keywords = new[] { "tile", "grid", "split image" }
)]
[AlgorithmInfo(
    Name = "图像规则网格分块与重叠扩展切分",
    CoreApi = "new Mat(Mat, Rect) / Mat.Clone / Cv2.Line / Cv2.CheckRange",
    ImplementationStrategy = "通过纯托管 ImageTilingCore 严格解析 Rows/Cols/Overlap/OutputMode 并执行尺寸覆盖与 200M 聚合像素 OOM 门禁；运行时经 ImageInputRuntimeContractEvaluator 校验 28 变体精确契约，对 CV_32F/CV_64F 输入执行 Cv2.CheckRange 拦截非有限值；每个子块按重叠钳位区域从原图无损克隆并保留原生位深与通道数，预览图统一经 OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas 转为 8 位 BGR 画布后绘制 Liang-Barsky 裁剪的黄色基准网格线段。",
    TimeComplexity = "O(W×H×C + Rows×Cols×Overlap)",
    TypicalLatency = "仅含子区域内存克隆与裁剪线段绘制，常规百万像素切分耗时约 1~5 毫秒（随切片总数与重叠面积线性增长）",
    SpaceComplexity = "O(W×H×C)（含大重叠率时随各子块总像素量增加，受 200000000 总像素预算门禁约束）",
    SuitableUseCases = new[] { "超高分辨率线阵或大靶面面阵图像切分为带重叠边界的子图块（Patch），供固定输入尺寸的深度学习小目标缺陷检测推理", "多区域并行统计或分区独立阈值分析前的规则网格拆解与可视化核对" },
    UnsuitableUseCases = new[] { "需要按指定固定像素宽高滑窗步进切分而非按行列数等分图像的滑窗采样场景", "下游算子仅接收单张 Image 端口而无法遍历 List<ImageWrapper> 集合的直连单图节点（Image 端口输出的是带黄框的整幅标注图）" },
    KnownLimitations = new[] { "图像宽度必须 >= Cols 且高度必须 >= Rows（且单边 <= 32768），聚合切片总像素受 200000000 上限门禁保护", "当图像宽高不能被 Cols/Rows 整除时，最后一列与最后一行的基准宽高会包含余数像素；且边缘子块因边界钳位其实际重叠扩边尺寸会小于内部子块", "OutputMode 参数仅接受 Array 或 Sequential（兼容预留项），运行时统一将全部切片封装为 List<ImageWrapper> 输出至 Tiles 端口" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ImageTilingImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageTilingCore))]
[OperatorGenerationDependency(typeof(ImageTilingImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待按行列网格切分的源图像，支持 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 位深的单通道、三通道 BGR 或四通道 BGRA 图像。")]
[OutputPort("Tiles", "切片列表", PortDataType.Any, Description = "按先行后列（行优先）顺序切分出的独立子图像集合，运行时类型为 List<ImageWrapper>，无损保留输入位深与通道数。")]
[OutputPort("Count", "切片数量", PortDataType.Integer, Description = "本次切分实际生成的子图像总块数（等于 Rows × Cols）。")]
[OutputPort("Image", "网格标注图像", PortDataType.Image, Description = "在 8 位 BGR 可视化画布上绘制了经视口裁剪的无重叠基准网格线框（BGR 黄色 1px）的预览图像。")]
[OperatorParam("Rows", "Rows", "int", Description = "垂直方向均匀切分的网格行数（范围 1~100），末行自动吸收高度整除余数。", DefaultValue = 2, Min = 1, Max = 100)]
[OperatorParam("Cols", "Cols", "int", Description = "水平方向均匀切分的网格列数（范围 1~100），末列自动吸收宽度整除余数。", DefaultValue = 2, Min = 1, Max = 100)]
[OperatorParam("Overlap", "Overlap", "int", Description = "每个基准网格子块向四周（上下左右）额外外扩的重叠像素宽度（单位 px，范围 0~10000，自动钳位至图像边界）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("OutputMode", "Output Mode", "enum", Description = "切片输出模式配置（兼容保留参数）：仅接受 Array 或 Sequential，当前运行时统一将全部子图块以 List<ImageWrapper> 列表输出到 Tiles 端口。", DefaultValue = "Array", Options = new[] { "Array|列表数组输出", "Sequential|顺序输出(兼容保留)" })]
public class ImageTilingOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageTiling;

    public ImageTilingOperator(ILogger<ImageTilingOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImageTilingCore.TryNormalizeInputImagePort(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        if (!TryGetInputImage(inputs, ImageTilingCore.ImageInputPort, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        if (!ImageTilingCore.TryResolveParameters(@operator, out var parameters, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var depth = src.Depth();
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_NONFINITE_INPUT: Input {depthName} image contains NaN or Infinity values."));
        }

        if (!ImageTilingCore.TryBuildTilingPlan(src.Width, src.Height, parameters, out var plan, out var planError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(planError));
        }

        var tiles = new List<ImageWrapper>(plan.Cells.Count);
        Mat? annotated = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            annotated = EnsureDepthSafeBgr8Canvas(src);
            var gridColor = new Scalar(0, 255, 255);

            foreach (var cell in plan.Cells)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var roi = new Rect(
                    cell.ExpandedRect.X,
                    cell.ExpandedRect.Y,
                    cell.ExpandedRect.Width,
                    cell.ExpandedRect.Height);

                using var tileMat = new Mat(src, roi);
                tiles.Add(new ImageWrapper(tileMat.Clone()));

                foreach (var seg in cell.GridSegments)
                {
                    DrawFixedPointSafeGridSegment(annotated, seg, gridColor);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            var output = new Dictionary<string, object>
            {
                { "Tiles", tiles },
                { "Count", tiles.Count }
            };

            var annotatedForOutput = annotated;
            annotated = null;
            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(annotatedForOutput, output)));
        }
        catch
        {
            foreach (var tile in tiles)
            {
                tile.Dispose();
            }

            tiles.Clear();
            annotated?.Dispose();
            throw;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageTilingCore.TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private static void DrawFixedPointSafeGridSegment(Mat canvas, ImageTilingSegment seg, Scalar color)
    {
        if (canvas.Empty())
        {
            return;
        }

        var maxCol = canvas.Cols - 1;
        var maxRow = canvas.Rows - 1;
        var x1 = Math.Clamp(seg.X1, 0, maxCol);
        var y1 = Math.Clamp(seg.Y1, 0, maxRow);
        var x2 = Math.Clamp(seg.X2, 0, maxCol);
        var y2 = Math.Clamp(seg.Y2, 0, maxRow);

        if (x1 == x2 || y1 == y2)
        {
            var minX = Math.Min(x1, x2);
            var maxX = Math.Max(x1, x2);
            var minY = Math.Min(y1, y2);
            var maxY = Math.Max(y1, y2);
            using var slice = canvas.SubMat(minY, maxY + 1, minX, maxX + 1);
            slice.SetTo(color);
            return;
        }

        DrawSubdividedLocalRoiLine(canvas, x1, y1, x2, y2, color, thickness: 1, depth: 0);
    }

    private static void DrawSubdividedLocalRoiLine(
        Mat canvas,
        int x1,
        int y1,
        int x2,
        int y2,
        Scalar color,
        int thickness,
        int depth)
    {
        const int maxLocalSpan = 8_192;
        if (depth < 8 && (Math.Abs(x2 - x1) > maxLocalSpan || Math.Abs(y2 - y1) > maxLocalSpan))
        {
            var midX = (x1 + x2) / 2;
            var midY = (y1 + y2) / 2;
            DrawSubdividedLocalRoiLine(canvas, x1, y1, midX, midY, color, thickness, depth + 1);
            DrawSubdividedLocalRoiLine(canvas, midX, midY, x2, y2, color, thickness, depth + 1);
            return;
        }

        var pad = Math.Max(2, thickness + 2);
        var roiX = Math.Max(0, Math.Min(x1, x2) - pad);
        var roiY = Math.Max(0, Math.Min(y1, y2) - pad);
        var roiRight = Math.Min(canvas.Cols, Math.Max(x1, x2) + pad + 1);
        var roiBottom = Math.Min(canvas.Rows, Math.Max(y1, y2) + pad + 1);
        if (roiRight <= roiX || roiBottom <= roiY)
        {
            return;
        }

        using var sub = canvas.SubMat(roiY, roiBottom, roiX, roiRight);
        Cv2.Line(sub, new Point(x1 - roiX, y1 - roiY), new Point(x2 - roiX, y2 - roiY), color, thickness);
    }

    private static Mat EnsureDepthSafeSingleChannelGray(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();
        if (channels == 1 || (depth != MatType.CV_16S && depth != MatType.CV_64F))
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        }

        var targetType = depth == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        Mat[]? ch = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            var luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        finally
        {
            if (ch is not null)
            {
                for (var i = 0; i < ch.Length; i++)
                {
                    ch[i]?.Dispose();
                }
            }
        }
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        using var luma = EnsureDepthSafeSingleChannelGray(src);
        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        using var gray8 = new Mat();
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
        {
            luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
        }
        else
        {
            var range = maxVal - minVal;
            var scale = 255.0 / range;
            if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
            }
            else
            {
                using var half = new Mat();
                luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
                var halfMin = minVal * 0.5;
                var halfRange = (maxVal * 0.5) - halfMin;
                var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
                if (double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
                {
                    half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
                }
                else
                {
                    Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
                }
            }
        }

        return OperatorImageDepthHelper.EnsureBgrColor(gray8);
    }
}
