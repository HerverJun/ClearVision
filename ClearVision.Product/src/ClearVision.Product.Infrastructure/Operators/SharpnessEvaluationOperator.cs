using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "清晰度评估",
    Description = "评估图像的对焦清晰度。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "focus",
    Keywords = new[] { "sharpness", "focus", "blur", "laplacian", "tenengrad" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多算子双精度焦点清晰度评估与分块不确定度估计",
    CoreApi = "MeasurementRoiHelper.ResolveRoi -> ConvertTo(CV_64FC1) -> Laplacian方差 / Brenner / Tenengrad(Sobel) / SMD -> ComputeTileScores(最多4x4分块标准误)",
    ImplementationStrategy = "裁剪目标 ROI 并转换为 64 位双精度灰度矩阵以避免高深位梯度平方溢出，按选定聚焦评价函数（Laplacian 方差、Brenner 水平跨步差分、Tenengrad Sobel 梯度能量或 SMD 正交绝对差分）计算全局清晰度得分，同时将 ROI 划分为最多 4×4 子块估算空间评分标准差与标准误，支持叠加渲染、引用计数零拷贝直通或纯数据三种输出策略。",
    TimeComplexity = "O(W_roi*H_roi)（全局计算与不重叠子块划分各遍历一次 ROI，总复杂度严格线性）",
    TypicalLatency = "1080p 全图 ROI 在 None/Passthrough 策略下约 2~8 ms（FullOverlay 额外增加一次原图克隆开销）",
    SpaceComplexity = "O(W_roi*H_roi)（64F 灰度与导数中间矩阵）",
    SuitableUseCases = new[] { "工业镜头安装调焦辅助、电动变倍镜头自动对焦（AF）闭环寻优及产线振动失焦/镜头起雾实时在线监控。" },
    UnsuitableUseCases = new[] { "大面积纯白/纯黑无纹理视场（缺乏边缘梯度会导致清晰对焦图像的评分依然接近 0）。", "跨不同纹理内容或不同照度增益场景直接比较绝对清晰度分值。" },
    KnownLimitations = new[] { "内置默认阈值（Laplacian=100、Brenner=30、Tenengrad=800、SMD=10）仅针对 8 位（CV_8U）图像标定；输入 16U 等高深位图像且处于 PerMethodDefault 模式时 DecisionReady=false，不产生 IsSharp 布尔结果。", "强高斯白噪声或椒盐噪点会显著虚增二阶导数（Laplacian）的方差得分，高噪场景建议改用 Tenengrad 或前置轻度平滑。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(SharpnessImageContractProvider))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待评估对焦清晰度的单通道灰度或 3/4 通道图像（内部在 64 位双精度灰度域计算梯度焦点评分）。")]
[OutputPort("Score", "Score", PortDataType.Float, Description = "ROI 区域实测清晰度评分标量（数值越大代表高频边缘越锐利、对焦越清晰；量纲随算法与位深变化）。")]
[OutputPort("IsSharp", "是否清晰", PortDataType.Boolean, Description = "仅 DecisionReady=true 时产生。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "按输出策略生成的叠加评分框图像（FullOverlay）或零拷贝共享原图（Passthrough）；None 策略下不输出该端口。")]
[OperatorOutputRule("Image", AvailableWhenAll = new[] { "OutputImagePolicy!=None" }, ReasonCode = "SHARPNESS_IMAGE_POLICY")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "Laplacian", Options = new[] { "Laplacian|Laplacian二阶导方差", "Brenner|Brenner隔像素水平平方梯度", "Tenengrad|Tenengrad双向Sobel梯度平方均值", "SMD|SMD邻域灰度绝对差分均值" }, Description = "对焦清晰度评价算子：Laplacian 对高频细节极敏感，Tenengrad 抗噪均衡适合边缘丰富场景，Brenner/SMD 计算轻量适合实时自动对焦。")]
[OperatorParam("ThresholdMode", "Threshold Mode", "enum", DefaultValue = "PerMethodDefault", Options = new[] { "PerMethodDefault|按算法8位默认经验阈值", "Manual|手动指定阈值" }, Description = "清晰判定阈值来源：默认经验阈值仅针对 8 位图像校准（16 位等高深位图像未开启手动阈值时跳过布尔判定）。")]
[OperatorParam("Threshold", "Threshold", "double", DefaultValue = 100.0, Min = 0.0, Description = "Manual 手动阈值模式下的清晰度合格最低评分下限（>= 0，实测 Score >= 该值时判定 IsSharp 为 true）。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Description = "对焦评估 ROI 左上角水平像素坐标（px）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Description = "对焦评估 ROI 左上角垂直像素坐标（px）。")]
[OperatorParam("RoiW", "ROI Width", "int", DefaultValue = 0, Description = "对焦评估 ROI 水平像素宽度（px，设为 0 时默认使用从 RoiX 到图像右边界的宽度；Brenner 模式要求宽度 >= 3）。")]
[OperatorParam("RoiH", "ROI Height", "int", DefaultValue = 0, Description = "对焦评估 ROI 垂直像素高度（px，设为 0 时默认使用从 RoiY 到图像底边界的高度；SMD 模式要求宽高均 >= 2）。")]
[OperatorParam("OutputImagePolicy", "Output Image Policy", "enum", DefaultValue = "FullOverlay", Options = new[] { "FullOverlay|绘制ROI与清晰度叠加图", "Passthrough|零拷贝直通共享原图", "None|不输出图像（纯数据模式）" }, Description = "输出图像生成策略：高频在线自动对焦推荐使用 Passthrough 或 None 以消除整图克隆与文字绘制开销。")]
public class SharpnessEvaluationOperator : OperatorBase
{
    // Passthrough shares the upstream ImageWrapper via AddRef() to prevent Use-After-Return pool corruption.

    private static readonly IReadOnlyDictionary<string, double> DefaultThresholds =
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["Laplacian"] = 100.0,
            ["Brenner"] = 30.0,
            ["Tenengrad"] = 800.0,
            ["SMD"] = 10.0
        };

    public override OperatorType OperatorType => OperatorType.SharpnessEvaluation;

    public SharpnessEvaluationOperator(ILogger<SharpnessEvaluationOperator> logger) : base(logger)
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

        var method = ResolveMethod(GetStringParam(@operator, "Method", "Laplacian"));
        if (method == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Method must be Laplacian/Brenner/Tenengrad/SMD"));
        }

        var thresholdMode = GetStringParam(@operator, "ThresholdMode", "PerMethodDefault");
        var thresholdUsed = ResolveThreshold(@operator, method, thresholdMode);
        if (double.IsNaN(thresholdUsed))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ThresholdMode must be PerMethodDefault or Manual"));
        }

        var outputImagePolicy = ResolveOutputImagePolicy(GetStringParam(@operator, "OutputImagePolicy", "FullOverlay"));
        if (outputImagePolicy == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("OutputImagePolicy must be FullOverlay, Passthrough, or None"));
        }

        var roi = MeasurementRoiHelper.ResolveRoi(@operator, src.Width, src.Height);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ROI is invalid"));
        }
        using var roiSource = new Mat(src, roi);
        using var convertedRoiGray = new Mat();
        var roiGray = roiSource;
        if (roiSource.Channels() != 1)
        {
            Cv2.CvtColor(
                roiSource,
                convertedRoiGray,
                roiSource.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
            roiGray = convertedRoiGray;
        }

        if ((method == "Brenner" && roiGray.Cols < 3) ||
            (method == "SMD" && (roiGray.Cols < 2 || roiGray.Rows < 2)))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(BuildFailure(
                "IMAGE_MODE_DEPTH_UNSUPPORTED",
                src,
                method,
                "ROI is too small for the selected sharpness method.")));
        }

        var score = method switch
        {
            "Laplacian" => ComputeLaplacianVariance(roiGray),
            "Brenner" => ComputeBrenner(roiGray),
            "Tenengrad" => ComputeTenengrad(roiGray),
            "SMD" => ComputeSmd(roiGray),
            _ => ComputeLaplacianVariance(roiGray)
        };
        var tileScores = ComputeTileScores(roiGray, method);
        var tileStdDev = tileScores.Count > 0
            ? MeasurementStatisticsHelper.ComputePopulationStdDev(tileScores, tileScores.Average())
            : 0.0;
        var tileStdError = MeasurementStatisticsHelper.ComputeStandardError(tileStdDev, tileScores.Count);

        var usesManualThreshold = thresholdMode.Equals("Manual", StringComparison.OrdinalIgnoreCase);
        var decisionReady = usesManualThreshold || roiGray.Depth() == MatType.CV_8U;
        var isSharp = decisionReady ? score >= thresholdUsed : (bool?)null;
        var marginToThreshold = decisionReady ? score - thresholdUsed : double.NaN;
        var normalizedScore = decisionReady && thresholdUsed > 1e-9 ? score / thresholdUsed : double.NaN;
        var scoreUnit = method == "SMD" ? "NativeIntensity" : "NativeIntensitySquared";
        var thresholdCalibration = usesManualThreshold
            ? "ManualNativeScoreUnit"
            : roiGray.Depth() == MatType.CV_8U
                ? "PerMethodDefault8U"
                : "PerMethodDefault8UOnly_NotCalibratedForInputDepth";

        var additionalData = new Dictionary<string, object>
        {
            { "Score", score },
            { "Method", method },
            { "ThresholdMode", thresholdMode },
            { "ThresholdUsed", thresholdUsed },
            { "DecisionReady", decisionReady },
            { "ScoreUnit", scoreUnit },
            { "ThresholdCalibration", thresholdCalibration },
            { "TileCount", tileScores.Count },
            { "ScoreStdDev", tileStdDev },
            { "ScoreStdError", tileStdError },
            { "StatusCode", "OK" },
            { "StatusMessage", "Success" },
            { "Confidence", MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(tileStdError) },
            { "UncertaintyPx", tileStdError }
        };
        if (decisionReady)
        {
            additionalData["IsSharp"] = isSharp!.Value;
            additionalData["NormalizedScore"] = normalizedScore;
            additionalData["MarginToThreshold"] = marginToThreshold;
        }

        var output = outputImagePolicy switch
        {
            "Passthrough" => CreateSharedImageOutput(imageWrapper, src, additionalData),
            "None" => CreateDataOutput(src, additionalData),
            _ => CreateImageOutput(CreateOverlayImage(src, roi, method, score, isSharp), additionalData)
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var method = ResolveMethod(GetStringParam(@operator, "Method", "Laplacian"));
        if (method == null)
        {
            return ValidationResult.Invalid("Method must be Laplacian/Brenner/Tenengrad/SMD");
        }

        var thresholdMode = GetStringParam(@operator, "ThresholdMode", "PerMethodDefault");
        if (!thresholdMode.Equals("PerMethodDefault", StringComparison.OrdinalIgnoreCase) &&
            !thresholdMode.Equals("Manual", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ThresholdMode must be PerMethodDefault or Manual");
        }

        var threshold = GetDoubleParam(@operator, "Threshold", 100);
        if (!double.IsFinite(threshold) || threshold < 0)
        {
            return ValidationResult.Invalid("Threshold must be finite and >= 0");
        }

        if (ResolveOutputImagePolicy(GetStringParam(@operator, "OutputImagePolicy", "FullOverlay")) == null)
        {
            return ValidationResult.Invalid("OutputImagePolicy must be FullOverlay, Passthrough, or None");
        }

        return ValidationResult.Valid();
    }

    private static string? ResolveMethod(string raw)
    {
        return raw switch
        {
            "Laplacian" => "Laplacian",
            "Brenner" => "Brenner",
            "Tenengrad" => "Tenengrad",
            "SMD" => "SMD",
            _ => null
        };
    }

    private static string? ResolveOutputImagePolicy(string raw)
    {
        return raw switch
        {
            "FullOverlay" => "FullOverlay",
            "Passthrough" => "Passthrough",
            "None" => "None",
            _ => null
        };
    }

    private static Dictionary<string, object> CreateSharedImageOutput(ImageWrapper imageWrapper, Mat src, Dictionary<string, object> additionalData)
    {
        var output = new Dictionary<string, object>
        {
            { "Image", imageWrapper.CreateSharedView() },
            { "Width", src.Width },
            { "Height", src.Height }
        };

        AddAdditionalData(output, additionalData);
        return output;
    }

    private static Dictionary<string, object> CreateDataOutput(Mat src, Dictionary<string, object> additionalData)
    {
        var output = new Dictionary<string, object>
        {
            { "Width", src.Width },
            { "Height", src.Height }
        };

        AddAdditionalData(output, additionalData);
        return output;
    }

    private static void AddAdditionalData(Dictionary<string, object> output, Dictionary<string, object> additionalData)
    {
        foreach (var kvp in additionalData)
        {
            if (!output.ContainsKey(kvp.Key))
            {
                output[kvp.Key] = kvp.Value;
            }
        }
    }

    private static Mat CreateOverlayImage(Mat src, Rect roi, string method, double score, bool? isSharp)
    {
        var resultImage = src.Clone();
        var palette = ResolveOverlayPalette(resultImage);
        Cv2.Rectangle(resultImage, roi, palette.Accent, 1);
        Cv2.PutText(resultImage, $"Sharpness[{method}]={score:F2}", new Point(8, 24), HersheyFonts.HersheySimplex, 0.6, palette.Text, 2);
        var decisionText = isSharp.HasValue ? (isSharp.Value ? "Sharp" : "Blur") : "Decision N/A";
        var decisionColor = isSharp.HasValue
            ? (isSharp.Value ? palette.Positive : palette.Negative)
            : palette.Accent;
        Cv2.PutText(resultImage, decisionText, new Point(8, 48), HersheyFonts.HersheySimplex, 0.7, decisionColor, 2);
        return resultImage;
    }

    private double ResolveThreshold(Operator @operator, string method, string thresholdMode)
    {
        if (thresholdMode.Equals("Manual", StringComparison.OrdinalIgnoreCase))
        {
            return GetDoubleParam(@operator, "Threshold", 100.0, 0);
        }

        if (thresholdMode.Equals("PerMethodDefault", StringComparison.OrdinalIgnoreCase) &&
            DefaultThresholds.TryGetValue(method, out var defaultThreshold))
        {
            return defaultThreshold;
        }

        return double.NaN;
    }

    private static double ComputeLaplacianVariance(Mat gray)
    {
        using var gray64 = new Mat();
        gray.ConvertTo(gray64, MatType.CV_64FC1);
        using var lap = new Mat();
        Cv2.Laplacian(gray64, lap, MatType.CV_64F);
        Cv2.MeanStdDev(lap, out _, out var stddev);
        return stddev[0] * stddev[0];
    }

    private static double ComputeBrenner(Mat gray)
    {
        using var gray64 = new Mat();
        gray.ConvertTo(gray64, MatType.CV_64FC1);
        var sum = 0.0;
        var idx = gray64.GetGenericIndexer<double>();
        for (var y = 0; y < gray64.Rows; y++)
        {
            for (var x = 0; x < gray64.Cols - 2; x++)
            {
                var diff = idx[y, x + 2] - idx[y, x];
                sum += diff * diff;
            }
        }

        return sum / Math.Max(1, gray64.Rows * gray64.Cols);
    }

    private static double ComputeTenengrad(Mat gray)
    {
        using var gray64 = new Mat();
        gray.ConvertTo(gray64, MatType.CV_64FC1);
        using var gradX = new Mat();
        using var gradY = new Mat();
        Cv2.Sobel(gray64, gradX, MatType.CV_64F, 1, 0, 3);
        Cv2.Sobel(gray64, gradY, MatType.CV_64F, 0, 1, 3);

        var idxX = gradX.GetGenericIndexer<double>();
        var idxY = gradY.GetGenericIndexer<double>();
        var sum = 0.0;

        for (var y = 0; y < gray.Rows; y++)
        {
            for (var x = 0; x < gray.Cols; x++)
            {
                var gx = idxX[y, x];
                var gy = idxY[y, x];
                sum += (gx * gx) + (gy * gy);
            }
        }

        return sum / Math.Max(1, gray.Rows * gray.Cols);
    }

    private static double ComputeSmd(Mat gray)
    {
        using var gray64 = new Mat();
        gray.ConvertTo(gray64, MatType.CV_64FC1);
        var idx = gray64.GetGenericIndexer<double>();
        var sum = 0.0;
        for (var y = 0; y < gray64.Rows - 1; y++)
        {
            for (var x = 0; x < gray64.Cols - 1; x++)
            {
                sum += Math.Abs(idx[y, x] - idx[y, x + 1]);
                sum += Math.Abs(idx[y, x] - idx[y + 1, x]);
            }
        }

        return sum / Math.Max(1, gray64.Rows * gray64.Cols);
    }

    private static List<double> ComputeTileScores(Mat gray, string method)
    {
        var tilesX = Math.Clamp(gray.Cols / 32, 1, 4);
        var tilesY = Math.Clamp(gray.Rows / 32, 1, 4);
        var tileScores = new List<double>(tilesX * tilesY);

        for (var tileY = 0; tileY < tilesY; tileY++)
        {
            var y0 = tileY * gray.Rows / tilesY;
            var y1 = (tileY + 1) * gray.Rows / tilesY;
            for (var tileX = 0; tileX < tilesX; tileX++)
            {
                var x0 = tileX * gray.Cols / tilesX;
                var x1 = (tileX + 1) * gray.Cols / tilesX;
                var rect = new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));

                using var tile = new Mat(gray, rect);
                var score = method switch
                {
                    "Laplacian" => ComputeLaplacianVariance(tile),
                    "Brenner" => ComputeBrenner(tile),
                    "Tenengrad" => ComputeTenengrad(tile),
                    "SMD" => ComputeSmd(tile),
                    _ => ComputeLaplacianVariance(tile)
                };

                if (double.IsFinite(score))
                {
                    tileScores.Add(score);
                }
            }
        }

        return tileScores;
    }

    private static string BuildFailure(string code, Mat src, string method, string diagnostic)
    {
        var contract = new SharpnessImageContractProvider()
            .GetContracts(OperatorType.SharpnessEvaluation, ["Image"], OperatorLifecycle.Stable)
            .Single();
        return ImageInputRuntimeContractEvaluator.FormatFailure(
            code,
            OperatorType.SharpnessEvaluation,
            contract,
            src,
            method,
            diagnostic);
    }

    private static (Scalar Text, Scalar Accent, Scalar Positive, Scalar Negative) ResolveOverlayPalette(Mat image)
    {
        var max = image.Depth() == MatType.CV_16U ? ushort.MaxValue : byte.MaxValue;
        if (image.Channels() == 1)
        {
            return (new Scalar(max), new Scalar(max * 0.75), new Scalar(max), new Scalar(max * 0.5));
        }

        if (image.Channels() == 4)
        {
            return (
                new Scalar(max, max, max, max),
                new Scalar(0, max, max, max),
                new Scalar(0, max, 0, max),
                new Scalar(0, 0, max, max));
        }

        return (
            new Scalar(max, max, max),
            new Scalar(0, max, max),
            new Scalar(0, max, 0),
            new Scalar(0, 0, max));
    }
}
