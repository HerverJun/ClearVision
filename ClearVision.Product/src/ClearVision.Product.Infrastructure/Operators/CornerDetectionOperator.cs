// CornerDetectionOperator.cs
// 角点检测算子
// 检测图像关键角点并输出点集结果
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "角点检测",
    Description = "使用 Harris 或 Shi-Tomasi 检测角点。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "corner",
    Keywords = new[] { "corner", "vertex", "harris", "shitomasi" }
)]
[AlgorithmInfo(
    Name = "Shi-Tomasi / Harris 角点检测与亚像素梯度正交精化",
    CoreApi = "Cv2.CvtColor(可选) -> Cv2.GoodFeaturesToTrack -> Cv2.CornerSubPix(winSize=5x5, maxIter=30, eps=0.01)",
    ImplementationStrategy = "将输入转换为单通道灰度图，构建局部邻域梯度协方差矩阵，按 Shi-Tomasi 最小特征值或 Harris 响应（k=0.04）筛选并执行最小欧氏距离非极大值抑制，随后统一在 5×5 半窗（11×11 邻域）内执行最多 30 次迭代的梯度点积正交亚像素角点精化。",
    TimeComplexity = "O(W*H*B^2 + N*I_sub)（B 为结构张量窗口尺寸，N 为检出角点数，I_sub 为亚像素迭代次数）",
    TypicalLatency = "1080p 图像（检出 100~500 个角点）通常 3~9 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "棋盘格相机标定板内角点、矩形工件顶点、十字靶标交叉点及图像配准跟踪特征点的亚像素提取。" },
    UnsuitableUseCases = new[] { "圆弧平滑过渡无双向梯度突变的边缘目标，或存在大幅尺度缩放变化的跨视角匹配（本身不具备尺度不变特征描述子）。" },
    KnownLimitations = new[] { "非单通道输入默认按 BGR2GRAY 转换，若输入为 4 通道 BGRA 图像需先由上游转为 BGR 或灰度。", "亚像素精化搜索半径固定为 5 px（11×11 窗口），当 MinDistance 小于 10 px 且多个角点紧邻时亚像素收敛可能受邻近边缘干扰。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待提取关键角点的单通道灰度图或 3 通道 BGR 彩色图像。")]
[OutputPort("Image", "角点标注图", PortDataType.Image, Description = "在原图副本上以红色十字准星标记全部检出角点位置的可视化图像。")]
[OutputPort("Corners", "角点列表", PortDataType.PointList, Description = "经 11×11 窗口亚像素精化后的角点浮点坐标列表（List<Position>，含双精度 X、Y 像素坐标）。")]
[OutputPort("Count", "角点数量", PortDataType.Integer, Description = "实际检出并通过非极大值最小间距抑制的关键角点总数。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "ShiTomasi", Options = new[] { "Harris|Harris自相关响应角点", "ShiTomasi|Shi-Tomasi最小特征值角点" }, Description = "角点响应度量算法：Shi-Tomasi 直接取梯度结构张量较小特征值，定位稳定性通常优于固定 k=0.04 的 Harris 响应。")]
[OperatorParam("MaxCorners", "Max Corners", "int", DefaultValue = 100, Min = 1, Max = 5000, Description = "按角点响应强度降序保留的最大角点数量上限（1~5000 个）。")]
[OperatorParam("QualityLevel", "Quality Level", "double", DefaultValue = 0.01, Min = 1E-06, Max = 1.0, Description = "角点最低响应质量比例系数（1e-6~1.0），低于全图最强角点响应乘以该系数的弱候选点将被剔除。")]
[OperatorParam("MinDistance", "Min Distance", "double", DefaultValue = 10.0, Min = 0.0, Max = 10000.0, Description = "保留角点之间的最小欧氏像素间距（0~10000 px），用于在强角点邻域执行空间非极大值抑制以防扎堆。")]
[OperatorParam("BlockSize", "Block Size", "int", DefaultValue = 3, Min = 2, Max = 31, Description = "计算每个像素邻域梯度导数协方差矩阵（结构张量）的平均窗口边长（2~31 px）。")]
public class CornerDetectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CornerDetection;

    public CornerDetectionOperator(ILogger<CornerDetectionOperator> logger) : base(logger)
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

        var method = GetStringParam(@operator, "Method", "ShiTomasi");
        var maxCorners = GetIntParam(@operator, "MaxCorners", 100, 1, 5000);
        var qualityLevel = GetDoubleParam(@operator, "QualityLevel", 0.01, 1e-6, 1.0);
        var minDistance = GetDoubleParam(@operator, "MinDistance", 10.0, 0.0, 10000.0);
        var blockSize = GetIntParam(@operator, "BlockSize", 3, 2, 31);

        using var gray = new Mat();
        if (src.Channels() == 1)
        {
            src.CopyTo(gray);
        }
        else
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }

        var useHarris = method.Equals("Harris", StringComparison.OrdinalIgnoreCase);
        using var noMask = new Mat();
        var corners = Cv2.GoodFeaturesToTrack(gray, maxCorners, qualityLevel, minDistance, noMask, blockSize, useHarris, 0.04);
        corners ??= Array.Empty<Point2f>();

        if (corners.Length > 0)
        {
            Cv2.CornerSubPix(
                gray,
                corners,
                new Size(5, 5),
                new Size(-1, -1),
                new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 30, 0.01));
        }

        var result = src.Clone();
        foreach (var c in corners)
        {
            var center = new Point((int)Math.Round(c.X), (int)Math.Round(c.Y));
            Cv2.DrawMarker(result, center, new Scalar(0, 0, 255), MarkerTypes.Cross, 12, 2);
        }

        var points = corners.Select(c => new Position(c.X, c.Y)).ToList();
        var output = new Dictionary<string, object>
        {
            { "Corners", points },
            { "Count", points.Count }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(result, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var method = GetStringParam(@operator, "Method", "ShiTomasi");
        var validMethods = new[] { "Harris", "ShiTomasi" };
        if (!validMethods.Contains(method, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Method must be Harris or ShiTomasi");
        }

        var maxCorners = GetIntParam(@operator, "MaxCorners", 100);
        if (maxCorners <= 0)
        {
            return ValidationResult.Invalid("MaxCorners must be greater than 0");
        }

        var quality = GetDoubleParam(@operator, "QualityLevel", 0.01);
        if (quality <= 0 || quality > 1.0)
        {
            return ValidationResult.Invalid("QualityLevel must be in (0, 1]");
        }

        return ValidationResult.Valid();
    }
}
