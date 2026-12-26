using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "清晰度评估",
    Description = "评估图像的对焦清晰度。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "focus",
    Keywords = new[] { "sharpness", "focus", "blur", "laplacian", "tenengrad" },
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "多算子双精度焦点清晰度评估与分块不确定度估计",
    CoreApi = "MeasurementRoiHelper.ClipToImage -> OperatorImageDepthHelper.EnsureSingleChannelGray -> ConvertTo(CV_64FC1) -> Laplacian方差 / Brenner / Tenengrad(Sobel) / SMD -> ComputeTileScores(最多4x4分块标准误)",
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
[OperatorGenerationDependency(typeof(SharpnessEvaluationCore))]
[OperatorGenerationDependency(typeof(SharpnessImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(MeasurementRoiHelper))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待评估对焦清晰度的单通道灰度或 3/4 通道图像（内部在 64 位双精度灰度域计算梯度焦点评分）。")]
[OutputPort("Score", "Score", PortDataType.Float, Description = "ROI 区域实测清晰度评分标量（数值越大代表高频边缘越锐利、对焦越清晰；量纲随算法与位深变化）。")]
[OutputPort("IsSharp", "是否清晰", PortDataType.Boolean, Description = "仅 DecisionReady=true 时产生。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "按输出策略生成的叠加评分框图像（FullOverlay）或零拷贝共享原图（Passthrough）；None 策略下不输出该端口。")]
[OperatorOutputRule("Image", AvailableWhenAll = new[] { "OutputImagePolicy!=None" }, ReasonCode = "SHARPNESS_IMAGE_POLICY")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "Laplacian", Options = new[] { "Laplacian|Laplacian二阶导方差", "Brenner|Brenner隔像素水平平方梯度", "Tenengrad|Tenengrad双向Sobel梯度平方均值", "SMD|SMD邻域灰度绝对差分均值" }, Description = "对焦清晰度评价算子：Laplacian 对高频细节极敏感，Tenengrad 抗噪均衡适合边缘丰富场景，Brenner/SMD 计算轻量适合实时自动对焦。")]
[OperatorParam("ThresholdMode", "Threshold Mode", "enum", DefaultValue = "PerMethodDefault", Options = new[] { "PerMethodDefault|按算法8位默认经验阈值", "Manual|手动指定阈值" }, Description = "清晰判定阈值来源：默认经验阈值仅针对 8 位图像校准（16 位等高深位图像未开启手动阈值时跳过布尔判定）。")]
[OperatorParam("Threshold", "Threshold", "double", DefaultValue = 100.0, Min = 0.0, Description = "Manual 手动阈值模式下的清晰度合格最低评分下限（>= 0，实测 Score >= 该值时判定 IsSharp 为 true）。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Min = 0, Description = "对焦评估 ROI 左上角水平像素坐标（px）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Min = 0, Description = "对焦评估 ROI 左上角垂直像素坐标（px）。")]
[OperatorParam("RoiW", "ROI Width", "int", DefaultValue = 0, Min = 0, Description = "对焦评估 ROI 水平像素宽度（px，设为 0 时默认使用从 RoiX 到图像右边界的宽度；Brenner 模式要求宽度 >= 3）。")]
[OperatorParam("RoiH", "ROI Height", "int", DefaultValue = 0, Min = 0, Description = "对焦评估 ROI 垂直像素高度（px，设为 0 时默认使用从 RoiY 到图像底边界的高度；SMD 模式要求宽高均 >= 2）。")]
[OperatorParam("OutputImagePolicy", "Output Image Policy", "enum", DefaultValue = "FullOverlay", Options = new[] { "FullOverlay|绘制ROI与清晰度叠加图", "Passthrough|零拷贝直通共享原图", "None|不输出图像（纯数据模式）" }, Description = "输出图像生成策略：高频在线自动对焦推荐使用 Passthrough 或 None 以消除整图克隆与文字绘制开销。")]
[OperatorParameterRule(
    "Threshold",
    DisabledWhenAll = new[] { "ThresholdMode!=Manual" },
    HiddenWhenAll = new[] { "ThresholdMode!=Manual" },
    IgnoredWhenAll = new[] { "ThresholdMode!=Manual" },
    ReasonCode = "SHARPNESS_THRESHOLD_ONLY_IN_MANUAL_MODE")]
public class SharpnessEvaluationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.SharpnessEvaluation;

    public SharpnessEvaluationOperator(ILogger<SharpnessEvaluationOperator> logger) : base(logger)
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

        if (!TryResolveValidatedParameters(@operator, out var p, out var parameterError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(parameterError));
        }

        if (!SharpnessEvaluationCore.TryClipRoi(src.Width, src.Height, p.RoiX, p.RoiY, p.RoiW, p.RoiH, out _, out var roiError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(roiError));
        }

        var roi = MeasurementRoiHelper.ClipToImage(p.RoiX, p.RoiY, p.RoiW, p.RoiH, src.Width, src.Height);
        var contractMode = SharpnessEvaluationCore.BuildContractMode(p.Method, p.ThresholdMode, p.OutputImagePolicy);
        if (!SharpnessEvaluationCore.TryValidateEffectiveRoiSize(roi.Width, roi.Height, p.Method, out var roiSizeDiagnostic))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(BuildFailure(
                "IMAGE_MODE_DEPTH_UNSUPPORTED",
                src,
                contractMode,
                roiSizeDiagnostic)));
        }

        using var roiSource = new Mat(src, roi);
        using var roiGray = OperatorImageDepthHelper.EnsureSingleChannelGray(roiSource);
        if (roiGray.Depth() is MatType.CV_32F or MatType.CV_64F && !Cv2.CheckRange(roiGray, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(BuildFailure(
                "IMAGE_NONFINITE_INPUT",
                src,
                contractMode,
                "ROI grayscale image contains NaN or Infinity values.")));
        }

        using var roiGray64 = new Mat();
        roiGray.ConvertTo(roiGray64, MatType.CV_64FC1);

        var (score, tileScores) = EvaluateScoreAndTiles(roiGray64, p.Method, cancellationToken);
        var tileStdDev = tileScores.Count > 0
            ? MeasurementStatisticsHelper.ComputePopulationStdDev(tileScores, tileScores.Average())
            : 0.0;
        var tileStdError = MeasurementStatisticsHelper.ComputeStandardError(tileStdDev, tileScores.Count);
        if (!double.IsFinite(score) || !double.IsFinite(tileStdDev) || !double.IsFinite(tileStdError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(BuildFailure(
                "IMAGE_NONFINITE_OUTPUT",
                src,
                contractMode,
                "Computed sharpness score overflowed to a non-finite value.")));
        }

        var decision = SharpnessEvaluationCore.EvaluateDecision(
            score, p.Method, p.ThresholdMode, p.ThresholdUsed, roiGray.Depth() == MatType.CV_8U);

        var additionalData = new Dictionary<string, object>
        {
            { "Score", score },
            { "Method", p.Method },
            { "ThresholdMode", p.ThresholdMode },
            { "ThresholdUsed", decision.ThresholdUsed },
            { "DecisionReady", decision.DecisionReady },
            { "ScoreUnit", decision.ScoreUnit },
            { "ThresholdCalibration", decision.ThresholdCalibration },
            { "TileCount", tileScores.Count },
            { "ScoreStdDev", tileStdDev },
            { "ScoreStdError", tileStdError },
            { "StatusCode", "OK" },
            { "StatusMessage", "Success" },
            { "Confidence", MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(tileStdError) },
            { "UncertaintyPx", tileStdError }
        };
        if (decision.DecisionReady)
        {
            additionalData["IsSharp"] = decision.IsSharp!.Value;
            additionalData["NormalizedScore"] = decision.NormalizedScore;
            additionalData["MarginToThreshold"] = decision.MarginToThreshold;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (p.OutputImagePolicy == "Passthrough")
        {
            additionalData["Image"] = imageWrapper.CreateSharedView();
            additionalData["Width"] = src.Width;
            additionalData["Height"] = src.Height;
            return Task.FromResult(OperatorExecutionOutput.Success(additionalData));
        }

        if (p.OutputImagePolicy == "None")
        {
            additionalData["Width"] = src.Width;
            additionalData["Height"] = src.Height;
            return Task.FromResult(OperatorExecutionOutput.Success(additionalData));
        }

        return Task.FromResult(OperatorExecutionOutput.Success(
            CreateOverlayOutput(src, roi, p.Method, score, decision.IsSharp, additionalData)));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveValidatedParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private bool TryResolveValidatedParameters(Operator @operator, out SharpnessValidatedParameters parameters, out string error)
    {
        parameters = default;

        if (!TryReadStringParamCaseInsensitive(@operator, "Method", "Laplacian", out var rawMethod, out error))
        {
            return false;
        }

        var method = SharpnessEvaluationCore.ResolveMethod(rawMethod);
        if (method == null)
        {
            error = "Method must be Laplacian/Brenner/Tenengrad/SMD";
            return false;
        }

        if (!TryReadStringParamCaseInsensitive(@operator, "ThresholdMode", "PerMethodDefault", out var rawThresholdMode, out error))
        {
            return false;
        }

        var thresholdMode = SharpnessEvaluationCore.ResolveThresholdMode(rawThresholdMode);
        if (thresholdMode == null)
        {
            error = "ThresholdMode must be PerMethodDefault or Manual";
            return false;
        }

        double thresholdUsed;
        if (thresholdMode == "Manual")
        {
            if (!TryReadStrictDoubleParam(@operator, "Threshold", 100.0, out thresholdUsed, out error) || thresholdUsed < 0.0)
            {
                if (string.IsNullOrEmpty(error))
                {
                    error = "Threshold must be finite and >= 0";
                }
                return false;
            }
        }
        else if (!SharpnessEvaluationCore.TryGetDefaultThreshold8U(method, out thresholdUsed))
        {
            error = "Failed to resolve default sharpness threshold";
            return false;
        }

        if (!TryReadStringParamCaseInsensitive(@operator, "OutputImagePolicy", "FullOverlay", out var rawOutputPolicy, out error))
        {
            return false;
        }

        var outputImagePolicy = SharpnessEvaluationCore.ResolveOutputImagePolicy(rawOutputPolicy);
        if (outputImagePolicy == null)
        {
            error = "OutputImagePolicy must be FullOverlay, Passthrough, or None";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "RoiX", 0, out var roiX, out error) ||
            !TryReadStrictIntParam(@operator, "RoiY", 0, out var roiY, out error) ||
            !TryReadStrictIntParam(@operator, "RoiW", 0, out var roiW, out error) ||
            !TryReadStrictIntParam(@operator, "RoiH", 0, out var roiH, out error))
        {
            if (string.IsNullOrEmpty(error))
            {
                error = "RoiX, RoiY, RoiW, and RoiH must be valid integers";
            }
            return false;
        }

        if (!SharpnessEvaluationCore.TryValidateStaticRoiParameters(roiX, roiY, roiW, roiH, method, out error))
        {
            return false;
        }

        parameters = new SharpnessValidatedParameters(method, thresholdMode, thresholdUsed, outputImagePolicy, roiX, roiY, roiW, roiH);
        return true;
    }

    private static bool TryFindSingleParameterCaseInsensitive(
        Operator @operator,
        string paramName,
        out Parameter? parameter,
        out string error)
    {
        parameter = null;
        error = string.Empty;
        var matches = @operator.Parameters
            .Where(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count > 1)
        {
            error = $"Duplicate parameter '{paramName}' with differing casing is not allowed.";
            return false;
        }

        parameter = matches.Count == 1 ? matches[0] : null;
        return true;
    }

    private static bool TryReadStringParamCaseInsensitive(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindSingleParameterCaseInsensitive(@operator, paramName, out var param, out error))
        {
            return false;
        }

        if (param?.Value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        value = param.Value is JsonElement je && je.ValueKind == JsonValueKind.String
            ? je.GetString() ?? defaultValue
            : Convert.ToString(param.Value, CultureInfo.InvariantCulture) ?? defaultValue;
        return true;
    }

    private static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindSingleParameterCaseInsensitive(@operator, paramName, out var param, out error))
        {
            return false;
        }

        if (param?.Value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        return SharpnessEvaluationCore.TryParseStrictDouble(param.Value, out value);
    }

    private static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindSingleParameterCaseInsensitive(@operator, paramName, out var param, out error))
        {
            return false;
        }

        if (param?.Value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        return SharpnessEvaluationCore.TryParseStrictInt(param.Value, out value);
    }

    private static (double Score, List<double> TileScores) EvaluateScoreAndTiles(
        Mat roiGray64, string method, CancellationToken cancellationToken)
    {
        var width = roiGray64.Cols;
        var height = roiGray64.Rows;
        var tiles = SharpnessEvaluationCore.BuildTileBounds(width, height);
        var tileScores = new List<double>(tiles.Length);

        if (method is "Brenner" or "SMD")
        {
            var pixelCount = width * height;
            var buffer = ArrayPool<double>.Shared.Rent(pixelCount);
            try
            {
                CopyDoubleMatToBuffer(roiGray64, buffer);
                var span = buffer.AsSpan(0, pixelCount);
                var globalScore = EvaluateBufferRegion(span, width, 0, 0, width, height, method);
                if (tiles.Length == 1)
                {
                    if (double.IsFinite(globalScore)) tileScores.Add(globalScore);
                    return (globalScore, tileScores);
                }

                foreach (var tile in tiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var tileScore = EvaluateBufferRegion(span, width, tile.X, tile.Y, tile.Width, tile.Height, method);
                    if (double.IsFinite(tileScore)) tileScores.Add(tileScore);
                }

                return (globalScore, tileScores);
            }
            finally
            {
                ArrayPool<double>.Shared.Return(buffer);
            }
        }

        var score = EvaluateFilterRegion(roiGray64, method);
        if (tiles.Length == 1)
        {
            if (double.IsFinite(score)) tileScores.Add(score);
            return (score, tileScores);
        }

        foreach (var tile in tiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var tileMat = new Mat(roiGray64, new Rect(tile.X, tile.Y, tile.Width, tile.Height));
            var tileScore = EvaluateFilterRegion(tileMat, method);
            if (double.IsFinite(tileScore)) tileScores.Add(tileScore);
        }

        return (score, tileScores);
    }

    private static double EvaluateBufferRegion(ReadOnlySpan<double> span, int stride, int x, int y, int w, int h, string method) =>
        method == "Brenner"
            ? SharpnessEvaluationCore.ComputeBrennerScore(span, stride, x, y, w, h)
            : SharpnessEvaluationCore.ComputeSmdScore(span, stride, x, y, w, h);

    private static double EvaluateFilterRegion(Mat gray64, string method) =>
        method == "Tenengrad" ? ComputeTenengrad64(gray64) : ComputeLaplacianVariance64(gray64);

    private static void CopyDoubleMatToBuffer(Mat gray64, double[] destination)
    {
        var rows = gray64.Rows;
        var cols = gray64.Cols;
        if (gray64.IsContinuous())
        {
            Marshal.Copy(gray64.Data, destination, 0, rows * cols);
            return;
        }

        for (var y = 0; y < rows; y++)
        {
            Marshal.Copy(gray64.Ptr(y), destination, y * cols, cols);
        }
    }

    private static double ComputeLaplacianVariance64(Mat gray64)
    {
        using var lap = new Mat();
        Cv2.Laplacian(gray64, lap, MatType.CV_64F, ksize: 1, scale: 1, delta: 0, borderType: BorderTypes.Reflect101 | BorderTypes.Isolated);
        Cv2.MeanStdDev(lap, out _, out var stddev);
        return stddev[0] * stddev[0];
    }

    private static double ComputeTenengrad64(Mat gray64)
    {
        using var gradX = new Mat();
        using var gradY = new Mat();
        Cv2.Sobel(gray64, gradX, MatType.CV_64F, 1, 0, ksize: 3, scale: 1, delta: 0, borderType: BorderTypes.Reflect101 | BorderTypes.Isolated);
        Cv2.Sobel(gray64, gradY, MatType.CV_64F, 0, 1, ksize: 3, scale: 1, delta: 0, borderType: BorderTypes.Reflect101 | BorderTypes.Isolated);
        using var gradX2 = new Mat();
        using var gradY2 = new Mat();
        Cv2.Multiply(gradX, gradX, gradX2);
        Cv2.Multiply(gradY, gradY, gradY2);
        return Cv2.Mean(gradX2).Val0 + Cv2.Mean(gradY2).Val0;
    }

    private Dictionary<string, object> CreateOverlayOutput(
        Mat src, Rect roi, string method, double score, bool? isSharp, Dictionary<string, object> additionalData)
    {
        Mat? resultImage = src.Clone();
        try
        {
            var palette = ResolveOverlayPalette(resultImage);
            Cv2.Rectangle(resultImage, roi, palette.Accent, 1);
            var scoreText = string.Create(CultureInfo.InvariantCulture, $"Sharpness[{method}]={score:F2}");
            Cv2.PutText(resultImage, scoreText, new Point(8, 24), HersheyFonts.HersheySimplex, 0.6, palette.Text, 2);
            var decisionText = isSharp.HasValue ? (isSharp.Value ? "Sharp" : "Blur") : "Decision N/A";
            var decisionColor = isSharp.HasValue ? (isSharp.Value ? palette.Positive : palette.Negative) : palette.Accent;
            Cv2.PutText(resultImage, decisionText, new Point(8, 48), HersheyFonts.HersheySimplex, 0.7, decisionColor, 2);

            var output = CreateImageOutput(resultImage, additionalData);
            resultImage = null;
            return output;
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    private static string BuildFailure(string code, Mat src, string contractMode, string diagnostic)
    {
        var contract = new SharpnessImageContractProvider()
            .GetContracts(OperatorType.SharpnessEvaluation, ["Image"], OperatorLifecycle.Stable)
            .Single();
        return ImageInputRuntimeContractEvaluator.FormatFailure(
            code, OperatorType.SharpnessEvaluation, contract, src, contractMode, diagnostic);
    }

    private static (Scalar Text, Scalar Accent, Scalar Positive, Scalar Negative) ResolveOverlayPalette(Mat image)
    {
        var max = OperatorImageDepthHelper.GetNominalMaxValue(image.Depth());
        return image.Channels() switch
        {
            1 => (new Scalar(max), new Scalar(max * 0.75), new Scalar(max), new Scalar(max * 0.5)),
            4 => (new Scalar(max, max, max, max), new Scalar(0, max, max, max), new Scalar(0, max, 0, max), new Scalar(0, 0, max, max)),
            _ => (new Scalar(max, max, max), new Scalar(0, max, max), new Scalar(0, max, 0), new Scalar(0, 0, max))
        };
    }
}
