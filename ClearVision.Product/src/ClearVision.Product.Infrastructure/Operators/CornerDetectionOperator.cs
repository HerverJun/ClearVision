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
    Description = "使用 Harris 或 Shi-Tomasi 检测角点，支持条件参数隔离、高位深保精度检测与安全亚像素精化。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "corner",
    Keywords = new[] { "corner", "vertex", "harris", "shitomasi", "角点" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "Shi-Tomasi / Harris 角点检测与自适应安全窗口亚像素梯度正交精化",
    CoreApi = "CornerDetectionCore + OperatorImageDepthHelper + Cv2.CheckRange(32F) -> Cv2.GoodFeaturesToTrack(CV_8UC1/CV_32FC1) -> Cv2.CornerSubPix(自适应安全半窗) -> 漂移/越界回退与去重",
    ImplementationStrategy = "支持 CV_8U/CV_16U/CV_32F（1/3/4 通道）输入图像（CV_32F 前置拦截 NaN/Infinity）：CV_8U 在原生 CV_8UC1 域执行，CV_16U 与有限 CV_32F 保留全动态范围在 CV_32FC1 浮点域执行（平坦常值图像直接短路返回 0 角点）；按 Shi-Tomasi 最小特征值或可调 HarrisK 的 Harris 响应结合开区间 QualityLevel ∈ (0,1) 与 MinDistance 非极大值抑制提取强角点，开启亚像素时依据图像尺寸自动规划或钳位安全搜索半窗执行梯度正交精化，并对非有限、越界或超窗漂移精化点执行像素级回退，最终在标准 CV_8UC3 画布上安全绘制十字准星。",
    TimeComplexity = "O(W*H*B^2 + N*R^2*I_sub)（B 为结构张量窗口尺寸，N 为检出角点数，R 为亚像素半窗半径，I_sub <= 30 为亚像素迭代次数）",
    TypicalLatency = "1080p 图像（检出 100~500 个角点）通常 3~9 ms",
    SpaceComplexity = "O(W*H)（单通道灰度/浮点工作缓冲与 CV_8UC3 可视化底图）",
    SuitableUseCases = new[]
    {
        "棋盘格相机标定板内角点、矩形工件顶点、十字靶标交叉点及图像配准跟踪特征点的亚像素提取。",
        "16 位工业相机与 32 位浮点预处理图像在不损失高动态量化精度前提下的关键角点定位。"
    },
    UnsuitableUseCases = new[]
    {
        "圆弧平滑过渡无双向梯度突变的边缘目标，或存在大幅尺度缩放变化的跨视角匹配（本身不具备尺度不变特征描述子）。"
    },
    KnownLimitations = new[]
    {
        "当图像宽或高小于 7 px 时，因不满足 OpenCV CornerSubPix 最小邻域边界 (2*win+5) 将自动跳过亚像素精化并保留整像素角点；小尺寸图像会自动将亚像素半窗钳位至最大安全半径。",
        "密集角点间距小于 2*SubPixWinSize+1 时邻近边缘可能拉偏亚像素收敛，建议缩小 SubPixWinSize 或关闭 EnableSubPixel；漂移超出搜索半窗或跳出图像边界的精化点会自动回退至原整像素角点。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(CornerDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(CornerDetectionCore))]
[OperatorGenerationDependency(typeof(CornerDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待提取关键角点的输入图像，支持 CV_8U / CV_16U / CV_32F 位深的 1/3/4 通道灰度、BGR 或 BGRA 图像。")]
[OutputPort("Image", "角点标注图", PortDataType.Image, Description = "在标准 CV_8UC3 可视化底图上以红色十字准星标记全部检出角点位置的结果图像。")]
[OutputPort("Corners", "角点列表", PortDataType.PointList, Description = "按角点响应强度降序排列的角点坐标列表（List<Position>，含双精度 X、Y 像素坐标）。")]
[OutputPort("Count", "角点数量", PortDataType.Integer, Description = "实际检出并通过非极大值最小间距抑制的关键角点总数。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "ShiTomasi", Options = new[] { "Harris|Harris自相关响应角点", "ShiTomasi|Shi-Tomasi最小特征值角点" }, Description = "角点响应度量算法：Shi-Tomasi 直接取梯度结构张量较小特征值，Harris 计算 det(M) - k*trace(M)^2 自相关响应。")]
[OperatorParam("MaxCorners", "Max Corners", "int", DefaultValue = 100, Min = 1, Max = 5000, Description = "按角点响应强度降序保留的最大角点数量上限（1~5000 个）。")]
[OperatorParam("QualityLevel", "Quality Level", "double", DefaultValue = 0.01, Min = 1E-06, Max = 0.999999, Description = "角点最低响应质量比例系数（严格开区间 (0, 1)），不高于全图最强角点响应乘以该系数的弱候选点将被剔除。")]
[OperatorParam("MinDistance", "Min Distance", "double", DefaultValue = 10.0, Min = 0.0, Max = 10000.0, Description = "保留角点之间的最小欧氏像素间距（0~10000 px），用于在强角点邻域执行空间非极大值抑制以防扎堆。")]
[OperatorParam("BlockSize", "Block Size", "int", DefaultValue = 3, Min = 2, Max = 31, Description = "计算每个像素邻域梯度导数协方差矩阵（结构张量）的平均窗口边长（2~31 px）。")]
[OperatorParam("HarrisK", "Harris自由参数K", "double", DefaultValue = 0.04, Min = 0.0001, Max = 0.2499, Description = "仅 Harris 模式生效：Harris 响应 det(M) - k*trace(M)^2 的迹惩罚系数（严格开区间 (0, 0.25)，经典经验值为 0.04）。")]
[OperatorParam("EnableSubPixel", "启用亚像素精化", "bool", DefaultValue = true, Description = "是否对检出角点执行梯度点积正交亚像素迭代精化（CornerSubPix）。")]
[OperatorParam("SubPixWinSize", "亚像素半窗半径", "int", DefaultValue = 5, Min = 1, Max = 32, Description = "仅启用亚像素精化时生效：亚像素搜索窗口半宽半径 r（实际邻域为 (2r+1)×(2r+1)，1~32 px；小尺寸图像会自动钳位至安全半径）。")]
[OperatorParameterRule(
    "HarrisK",
    DisabledWhenAll = new[] { "Method!=Harris" },
    HiddenWhenAll = new[] { "Method!=Harris" },
    IgnoredWhenAll = new[] { "Method!=Harris" },
    ReasonCode = "CORNER_DETECTION_HARRIS_K_ONLY_IN_HARRIS_MODE")]
[OperatorParameterRule(
    "SubPixWinSize",
    DisabledWhenAll = new[] { "EnableSubPixel==false" },
    HiddenWhenAll = new[] { "EnableSubPixel==false" },
    IgnoredWhenAll = new[] { "EnableSubPixel==false" },
    ReasonCode = "CORNER_DETECTION_SUBPIX_WINSIZE_ONLY_WHEN_SUBPIXEL_ENABLED")]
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

        var depth = src.Depth();
        var depthName = ToDepthName(depth);
        var hasNonFiniteFloat = depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true);
        if (!CornerDetectionCore.TryValidateImageLayout(depthName, src.Channels(), hasNonFiniteFloat, out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (!CornerDetectionCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        using var grayNative = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        if (depth == MatType.CV_32F && !Cv2.CheckRange(grayNative, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: Grayscale floating-point image contains non-finite values (NaN or Infinity)."));
        }

        Cv2.MinMaxLoc(grayNative, out double minValue, out double maxValue);
        if (!CornerDetectionCore.TryPlanFloatWorkingRange(minValue, maxValue, out var floatRangePlan, out var rangeError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(rangeError));
        }

        IReadOnlyList<CornerPoint2D> finalCorners = Array.Empty<CornerPoint2D>();
        if (!floatRangePlan.IsConstant)
        {
            Mat? convertedWorkingGray = null;
            try
            {
                Mat detectMat;
                if (depth == MatType.CV_8U)
                {
                    detectMat = grayNative;
                }
                else if (depth == MatType.CV_16U)
                {
                    convertedWorkingGray = new Mat();
                    grayNative.ConvertTo(convertedWorkingGray, MatType.CV_32FC1);
                    detectMat = convertedWorkingGray;
                }
                else if (!floatRangePlan.NeedsAffineScaling)
                {
                    detectMat = grayNative;
                }
                else
                {
                    convertedWorkingGray = new Mat();
                    if (floatRangePlan.SubtractOffsetFirst)
                    {
                        Cv2.Subtract(grayNative, new Scalar(floatRangePlan.OffsetToSubtract), convertedWorkingGray);
                        if (floatRangePlan.ScaleFactor != 1.0)
                        {
                            convertedWorkingGray.ConvertTo(convertedWorkingGray, MatType.CV_32FC1, floatRangePlan.ScaleFactor);
                        }
                    }
                    else
                    {
                        var shift = -floatRangePlan.OffsetToSubtract * floatRangePlan.ScaleFactor;
                        grayNative.ConvertTo(convertedWorkingGray, MatType.CV_32FC1, floatRangePlan.ScaleFactor, shift);
                    }

                    detectMat = convertedWorkingGray;
                }

                var useHarris = parameters.Method == CornerDetectionMethod.Harris;
                using var noMask = new Mat();
                var detected = Cv2.GoodFeaturesToTrack(
                    detectMat,
                    parameters.MaxCorners,
                    parameters.QualityLevel,
                    parameters.MinDistance,
                    noMask,
                    parameters.BlockSize,
                    useHarris,
                    parameters.EffectiveHarrisK) ?? Array.Empty<Point2f>();

                if (detected.Length > 0)
                {
                    var rawCorners = new CornerPoint2D[detected.Length];
                    var subPixBuffer = new Point2f[detected.Length];
                    for (var i = 0; i < detected.Length; i++)
                    {
                        rawCorners[i] = new CornerPoint2D(detected[i].X, detected[i].Y);
                        subPixBuffer[i] = detected[i];
                    }

                    var subPixPlan = CornerDetectionCore.PlanSubPixelWindow(
                        detectMat.Cols,
                        detectMat.Rows,
                        parameters.EnableSubPixel,
                        parameters.EffectiveSubPixWinSize,
                        detected.Length);

                    CornerPoint2D[]? refinedCorners = null;
                    if (subPixPlan.ShouldRunSubPixel)
                    {
                        var subPixResult = Cv2.CornerSubPix(
                            detectMat,
                            subPixBuffer,
                            new Size(subPixPlan.EffectiveHalfWindow, subPixPlan.EffectiveHalfWindow),
                            new Size(-1, -1),
                            new TermCriteria(
                                CriteriaTypes.Eps | CriteriaTypes.MaxIter,
                                CornerDetectionCore.SubPixMaxIterations,
                                CornerDetectionCore.SubPixEpsilon));

                        if (subPixResult is { Length: > 0 } && subPixResult.Length == subPixBuffer.Length)
                        {
                            refinedCorners = new CornerPoint2D[subPixResult.Length];
                            for (var i = 0; i < subPixResult.Length; i++)
                            {
                                refinedCorners[i] = new CornerPoint2D(subPixResult[i].X, subPixResult[i].Y);
                            }
                        }
                    }

                    finalCorners = CornerDetectionCore.SanitizeAndFinalizeCorners(
                        rawCorners,
                        refinedCorners,
                        detectMat.Cols,
                        detectMat.Rows,
                        subPixPlan.EffectiveHalfWindow,
                        parameters.MinDistance);
                }
            }
            finally
            {
                convertedWorkingGray?.Dispose();
            }
        }

        Mat? resultImage = null;
        try
        {
            resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
            for (var i = 0; i < finalCorners.Count; i++)
            {
                if (CornerDetectionCore.TryProjectToSafeDrawPoint(
                        finalCorners[i],
                        resultImage.Cols,
                        resultImage.Rows,
                        out var drawPoint))
                {
                    Cv2.DrawMarker(
                        resultImage,
                        new Point(drawPoint.X, drawPoint.Y),
                        new Scalar(0, 0, 255),
                        MarkerTypes.Cross,
                        12,
                        2);
                }
            }

            var points = new List<Position>(finalCorners.Count);
            for (var i = 0; i < finalCorners.Count; i++)
            {
                points.Add(new Position(finalCorners[i].X, finalCorners[i].Y));
            }

            var output = new Dictionary<string, object>
            {
                { "Corners", points },
                { "Count", points.Count }
            };

            var imageOutput = CreateImageOutput(resultImage, output);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        CornerDetectionCore.ValidateParameters(@operator);

    private static string ToDepthName(MatType depth)
    {
        if (depth == MatType.CV_8U) return "CV_8U";
        if (depth == MatType.CV_8S) return "CV_8S";
        if (depth == MatType.CV_16U) return "CV_16U";
        if (depth == MatType.CV_16S) return "CV_16S";
        if (depth == MatType.CV_32S) return "CV_32S";
        if (depth == MatType.CV_32F) return "CV_32F";
        if (depth == MatType.CV_64F) return "CV_64F";
        return depth.ToString();
    }
}
