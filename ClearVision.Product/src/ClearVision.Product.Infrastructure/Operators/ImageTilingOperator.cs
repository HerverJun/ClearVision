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
    CoreApi = "new Mat(Mat, Rect) / Mat.Clone / Cv2.Rectangle",
    ImplementationStrategy = "按 Rows×Cols 计算基准网格步长（末行与末列吸收整除余数以完整覆盖全图），将每个子块四周向外扩展 Overlap 像素并钳位在原图边界内克隆为独立 ImageWrapper 列表，同时在原图副本上绘制黄色基准分块框线。",
    TimeComplexity = "O(W×H×C + Rows×Cols×Overlap)",
    TypicalLatency = "仅含子区域内存克隆与矩形框绘制，常规百万像素切分耗时约 1~5 毫秒（随切片总数与重叠面积线性增长）",
    SpaceComplexity = "O(W×H×C)（含大重叠率时随各子块总像素量增加）",
    SuitableUseCases = new[] { "超高分辨率线阵或大靶面面阵图像切分为带重叠边界的子图块（Patch），供固定输入尺寸的深度学习小目标缺陷检测推理", "多区域并行统计或分区独立阈值分析前的规则网格拆解与可视化核对" },
    UnsuitableUseCases = new[] { "需要按指定固定像素宽高滑窗步进切分而非按行列数等分图像的滑窗采样场景", "下游算子仅接收单张 Image 端口而无法遍历 List<ImageWrapper> 集合的直连单图节点（Image 端口输出的是带黄框的整幅标注图）" },
    KnownLimitations = new[] { "当图像宽高不能被 Cols/Rows 整除时，最后一列与最后一行的基准宽高会包含余数像素；且边缘子块因边界钳位其实际重叠扩边尺寸会小于内部子块", "OutputMode 参数当前为兼容预留项，运行时无论选择 Array 或 Sequential 均一次性将全部切片封装为 List<ImageWrapper> 输出至 Tiles 端口" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待按行列网格切分的源图像，支持单通道灰度或多通道彩色图像。")]
[OutputPort("Tiles", "切片列表", PortDataType.Any, Description = "按先行后列（行优先）顺序切分出的独立子图像集合，运行时类型为 List<ImageWrapper>。")]
[OutputPort("Count", "切片数量", PortDataType.Integer, Description = "本次切分实际生成的子图像总块数（等于 Rows × Cols）。")]
[OutputPort("Image", "网格标注图像", PortDataType.Image, Description = "在输入图像克隆副本上绘制了无重叠基准网格线框（BGR 黄色 1px）的可视化预览图像。")]
[OperatorParam("Rows", "Rows", "int", Description = "垂直方向均匀切分的网格行数（范围 1~100），末行自动吸收高度整除余数。", DefaultValue = 2, Min = 1, Max = 100)]
[OperatorParam("Cols", "Cols", "int", Description = "水平方向均匀切分的网格列数（范围 1~100），末列自动吸收宽度整除余数。", DefaultValue = 2, Min = 1, Max = 100)]
[OperatorParam("Overlap", "Overlap", "int", Description = "每个基准网格子块向四周（上下左右）额外外扩的重叠像素宽度（单位 px，范围 0~10000，自动钳位至图像边界）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("OutputMode", "Output Mode", "enum", Description = "切片输出模式配置（兼容保留参数）：当前运行时统一将全部子图块以 List<ImageWrapper> 列表输出到 Tiles 端口。", DefaultValue = "Array", Options = new[] { "Array|列表数组输出", "Sequential|顺序输出(兼容保留)" })]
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
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var rows = GetIntParam(@operator, "Rows", 2, 1, 100);
        var cols = GetIntParam(@operator, "Cols", 2, 1, 100);
        var overlap = GetIntParam(@operator, "Overlap", 0, 0, 10000);

        var tileW = Math.Max(1, src.Width / cols);
        var tileH = Math.Max(1, src.Height / rows);
        var tiles = new List<ImageWrapper>();

        var annotated = src.Clone();
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var x = c * tileW;
                var y = r * tileH;
                var w = c == cols - 1 ? src.Width - x : tileW;
                var h = r == rows - 1 ? src.Height - y : tileH;

                var roiX = Math.Max(0, x - overlap);
                var roiY = Math.Max(0, y - overlap);
                var roiW = Math.Min(src.Width - roiX, w + overlap * 2);
                var roiH = Math.Min(src.Height - roiY, h + overlap * 2);
                var roi = new Rect(roiX, roiY, roiW, roiH);

                using var tileMat = new Mat(src, roi);
                tiles.Add(new ImageWrapper(tileMat.Clone()));

                Cv2.Rectangle(annotated, new Rect(x, y, w, h), new Scalar(0, 255, 255), 1);
            }
        }

        var output = new Dictionary<string, object>
        {
            { "Tiles", tiles },
            { "Count", tiles.Count }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(annotated, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var rows = GetIntParam(@operator, "Rows", 2);
        var cols = GetIntParam(@operator, "Cols", 2);
        if (rows <= 0 || cols <= 0)
        {
            return ValidationResult.Invalid("Rows and Cols must be greater than 0");
        }

        var overlap = GetIntParam(@operator, "Overlap", 0);
        if (overlap < 0)
        {
            return ValidationResult.Invalid("Overlap must be >= 0");
        }

        return ValidationResult.Valid();
    }
}
