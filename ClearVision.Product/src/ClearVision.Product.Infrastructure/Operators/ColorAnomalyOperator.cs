using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.AI.Unsupervised;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "颜色分布异常检测",
    Description = "基于正常品（OK）在 CIE Lab 空间建立 6 维颜色与纹理多元高斯正常包络，通过马氏距离检出色差、混料、污渍、泛黄与涂胶异常。",
    CategoryId = OperatorCategoryId.DefectDetection,
    IconName = "color-anomaly",
    Keywords = new[] { "color anomaly", "lab", "mahalanobis", "色差", "颜色分布", "无监督", "涂胶", "均匀材质" },
    Version = "1.0.0",
    Tags = new[] { "unsupervised", "color-anomaly", "defect-detection" }
)]
[OperatorImageContractProvider(typeof(ColorAnomalyImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(ColorAnomalyCore))]
[OperatorParameterRule("ModelPath", RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    ResourceKind = OperatorResourceKind.ModelResource, ReasonCode = "COLOR_ANOMALY_MODEL_PATH_REQUIRED")]
[AlgorithmInfo(
    Name = "CIE Lab 6 维色彩与局部纹理多元高斯马氏距离无监督异常检测",
    CoreApi = "OpenCvSharp BGR2Lab + ColorAnomalyCore (6-D Lab Mean/Std Regularized Covariance & Mahalanobis Distance)",
    ImplementationStrategy = "从单文件 .cvcolor.json 加载经 OK 正常品学习得到的 Lab 6 维均值向量与正则化协方差逆矩阵（带引用计数缓存）；推理时将 BGR 图像转换至 CIE Lab 空间并按模型滑窗计算每块特征到正常分布的马氏距离，生成像素级异常分数图、Turbo 热力图与二值异常掩码，综合异常得分与异常面积占比进行 OK/NG 判定。",
    TimeComplexity = "O(W*H)",
    TypicalLatency = "纯 CPU 约 2~6 ms（640×480 图像）",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[]
    {
        "涂胶颜色/断胶、药片色差混料、线束护套颜色偏离及布匹/板材局部脏污泛黄检测。",
        "无需人工微调 HSV/RGB 固定区间，直接通过一批正常品自动学习允许的颜色波动范围。"
    },
    UnsuitableUseCases = new[]
    {
        "单幅图像内同时包含多种截然不同色彩图案的复杂多色物体（请改用 VariationModel 或 AnomalyDetection）。",
        "强反光高光变化剧烈且未配置偏振/稳定光源的环境。"
    },
    KnownLimitations = new[]
    {
        "仅支持 8 位 3 通道 BGR 彩色图像输入；灰度图无法执行 Lab 色彩建模。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测的 8 位 3 通道 BGR 彩色图像。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "在输入图像上绘制异常色块外接框、得分与异常面积占比的可视化结果图像。")]
[OutputPort("AnomalyMap", "异常热力图", PortDataType.Image, Description = "基于马氏距离归一化响应生成的 Turbo 伪彩色热力图像。")]
[OutputPort("AnomalyMask", "异常掩码", PortDataType.Image, Description = "经最小面积过滤后的 8 位单通道异常区域二值掩码。")]
[OutputPort("AnomalyScore", "异常分数", PortDataType.Float, Description = "图像级最高归一化颜色偏离分数（0.0~1.0）。")]
[OutputPort("AbnormalAreaRatio", "异常面积占比", PortDataType.Float, Description = "有效异常区域像素占检测区域总像素的比例（0.0~1.0）。")]
[OutputPort("IsAnomaly", "是否异常", PortDataType.Boolean, Description = "当有效异常得分达到 ScoreThreshold 且异常面积占比达到 MinAbnormalAreaRatio 时输出 true。")]
[OutputPort("DefectCount", "异常区域数", PortDataType.Integer, Description = "通过最小面积过滤的异常色块连通域数量。")]
[OutputPort("Diagnostics", "诊断信息", PortDataType.Any, Description = "包含模型来源、训练块数、生效阈值及面积占比的结构化诊断字典。")]
[OperatorParam("ModelPath", "颜色模型路径", "file", DefaultValue = "", IsRequired = true, Description = "通过无监督模型工作台生成的颜色正常分布模型文件（.cvcolor.json）。")]
[OperatorParam("ScoreThreshold", "异常判定阈值", "double", DefaultValue = 0.35, Min = 0.01, Max = 1.0, Description = "判定局部像素块色偏异常的归一化得分阈值（0.01~1.0）。")]
[OperatorParam("MinAbnormalAreaRatio", "最小异常面积占比", "double", DefaultValue = 0.005, Min = 0.0, Max = 1.0, Description = "触发图像级 NG（IsAnomaly=true）所需的最低异常面积比例（默认 0.005 即 0.5%）。")]
[OperatorParam("MinDefectArea", "最小缺陷面积", "int", DefaultValue = 25, Min = 1, Max = 10000000, Description = "保留为有效异常色块的最小连通域像素面积（px²，默认 25）。")]
public sealed class ColorAnomalyOperator : OperatorBase
{
    private static readonly RefCountedResourceCache<string, ColorAnomalyModelAsset> ModelCache = new(
        defaultCapacity: 8,
        disposeResource: static _ => { },
        comparer: StringComparer.OrdinalIgnoreCase);

    public ColorAnomalyOperator(ILogger<ColorAnomalyOperator> logger)
        : base(logger)
    {
    }

    public override OperatorType OperatorType => OperatorType.ColorAnomaly;

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return OperatorExecutionOutput.Failure(contractError);
        }

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return OperatorExecutionOutput.Failure("Input image is required for ColorAnomaly inference.");
        }

        if (!TryValidateAndReadParameters(
                @operator,
                out var modelPath,
                out var scoreThreshold,
                out var minAreaRatio,
                out var minDefectArea,
                out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        var resolvedPath = Path.GetFullPath(modelPath);
        if (!File.Exists(resolvedPath))
        {
            return OperatorExecutionOutput.Failure($"Color anomaly model file not found: {resolvedPath}");
        }

        RefCountedResourceCache<string, ColorAnomalyModelAsset>.Lease lease;
        try
        {
            var cacheKey = ResourceFingerprint.BuildFileMetadataKey(resolvedPath);
            lease = ModelCache.GetOrAdd(cacheKey, _ => ColorAnomalyCore.Load(resolvedPath));
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure($"Failed to load color anomaly model: {ex.Message}");
        }

        using (lease)
        {
            var asset = lease.Resource;
            var src = imageWrapper.GetMat();
            if (src.Empty())
            {
                return OperatorExecutionOutput.Failure("Input image is empty.");
            }

            return await RunCpuBoundWork(() =>
                EvaluateMat(src, asset, resolvedPath, scoreThreshold, minAreaRatio, minDefectArea, cancellationToken),
                cancellationToken);
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        TryValidateAndReadParameters(@operator, out _, out _, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private bool TryValidateAndReadParameters(
        Operator @operator,
        out string modelPath,
        out double scoreThreshold,
        out double minAreaRatio,
        out int minDefectArea,
        out string error)
    {
        modelPath = string.Empty;
        scoreThreshold = 0.35;
        minAreaRatio = 0.005;
        minDefectArea = 25;
        error = string.Empty;

        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!seenNames.Add(param.Name))
            {
                error = $"Duplicate parameter '{param.Name}' with differing casing is not allowed.";
                return false;
            }
        }

        modelPath = GetStringParam(@operator, "ModelPath", string.Empty);
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            error = "ModelPath is required for ColorAnomaly.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "ScoreThreshold", 0.35, out scoreThreshold) ||
            !double.IsFinite(scoreThreshold) || scoreThreshold < 0.01 || scoreThreshold > 1.0)
        {
            error = "ScoreThreshold must be a finite number between 0.01 and 1.0.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "MinAbnormalAreaRatio", 0.005, out minAreaRatio) ||
            !double.IsFinite(minAreaRatio) || minAreaRatio < 0.0 || minAreaRatio > 1.0)
        {
            error = "MinAbnormalAreaRatio must be a finite number between 0.0 and 1.0.";
            return false;
        }

        minDefectArea = GetIntParam(@operator, "MinDefectArea", 25);
        if (minDefectArea < 1)
        {
            error = "MinDefectArea must be >= 1.";
            return false;
        }

        return true;
    }

    private static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        value = defaultValue;
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (param?.Value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return true;
        }

        switch (param.Value)
        {
            case bool:
                return false;
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd))
                {
                    value = jd;
                    return double.IsFinite(jd);
                }

                return je.ValueKind == JsonValueKind.String &&
                       double.TryParse(je.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                       double.IsFinite(value);
            case string s:
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                       double.IsFinite(value);
            default:
                return double.TryParse(Convert.ToString(param.Value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                       double.IsFinite(value);
        }
    }

    internal static OperatorExecutionOutput EvaluateMat(
        Mat src,
        ColorAnomalyModelAsset asset,
        string resolvedModelPath,
        double scoreThreshold,
        double minAreaRatio,
        int minDefectArea,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var cropped = ApplyRoiIfConfigured(src, asset.Roi);
        using var bgr = EnsureBgr(cropped);
        using var lab = new Mat();
        Cv2.CvtColor(bgr, lab, ColorConversionCodes.BGR2Lab);

        cancellationToken.ThrowIfCancellationRequested();
        var labBytes = ExtractContiguousBytes(lab);
        var analysis = ColorAnomalyCore.AnalyzeLabPixels(labBytes, lab.Width, lab.Height, asset, scoreThreshold);

        using var rawMask = new Mat(lab.Height, lab.Width, MatType.CV_8UC1);
        Marshal.Copy(analysis.BinaryMask, 0, rawMask.Data, analysis.BinaryMask.Length);

        Mat? filteredMask = null;
        Mat? heatmap = null;
        Mat? vis = null;
        ImageWrapper? visWrapper = null;
        ImageWrapper? heatmapWrapper = null;
        ImageWrapper? maskWrapper = null;
        try
        {
            filteredMask = new Mat(lab.Height, lab.Width, MatType.CV_8UC1, Scalar.All(0));
            var boxes = new List<Rect>();
            double filteredArea = 0.0;
            Cv2.FindContours(rawMask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            for (var i = 0; i < contours.Length; i++)
            {
                if ((i & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                var area = Cv2.ContourArea(contours[i]);
                if (area >= minDefectArea)
                {
                    filteredArea += area;
                    boxes.Add(Cv2.BoundingRect(contours[i]));
                    Cv2.DrawContours(filteredMask, contours, i, Scalar.All(255), thickness: -1);
                }
            }

            var totalPixels = Math.Max(1, lab.Width * lab.Height);
            var effectiveAreaRatio = filteredArea / totalPixels;
            // 保留与当前阈值无关的真实连续分数供阈值校准与监控观测，IsAnomaly 严格结合面积与阈值判定
            var rawScore = analysis.AnomalyScore;
            var isAnomaly = boxes.Count > 0 && rawScore >= scoreThreshold && effectiveAreaRatio >= minAreaRatio;

            using var scoreFloat = new Mat(lab.Height, lab.Height > 0 ? lab.Width : 1, MatType.CV_32FC1);
            Marshal.Copy(analysis.NormalizedScoreMap, 0, scoreFloat.Data, analysis.NormalizedScoreMap.Length);
            using var blurred = new Mat();
            Cv2.GaussianBlur(scoreFloat, blurred, new Size(0, 0), 2.5);
            using var score8U = new Mat();
            blurred.ConvertTo(score8U, MatType.CV_8UC1, 255.0);
            heatmap = new Mat();
            Cv2.ApplyColorMap(score8U, heatmap, ColormapTypes.Turbo);

            vis = bgr.Clone();
            foreach (var box in boxes)
            {
                Cv2.Rectangle(vis, box, new Scalar(0, 0, 255), 2);
            }

            var statusColor = isAnomaly ? new Scalar(0, 0, 255) : new Scalar(0, 200, 0);
            Cv2.PutText(
                vis,
                $"{(isAnomaly ? "NG" : "OK")} Score:{rawScore:F3} Area:{effectiveAreaRatio * 100.0:F2}%",
                new Point(10, 26),
                HersheyFonts.HersheySimplex,
                0.65,
                statusColor,
                2);

            var diagnostics = new Dictionary<string, object>
            {
                ["ModelPath"] = resolvedModelPath,
                ["ColorSpace"] = asset.ColorSpace,
                ["PatchSize"] = asset.PatchSize,
                ["PatchStride"] = asset.PatchStride,
                ["TrainingImageCount"] = asset.TrainingImageCount,
                ["TrainingPatchCount"] = asset.TrainingPatchCount,
                ["ScoreThreshold"] = scoreThreshold,
                ["MinAbnormalAreaRatio"] = minAreaRatio,
                ["RawAnomalyScore"] = rawScore,
                ["RawAbnormalAreaRatio"] = analysis.AbnormalAreaRatio,
                ["EffectiveAbnormalAreaRatio"] = effectiveAreaRatio
            };

            visWrapper = new ImageWrapper(vis);
            vis = null;
            heatmapWrapper = new ImageWrapper(heatmap);
            heatmap = null;
            maskWrapper = new ImageWrapper(filteredMask);
            filteredMask = null;

            var output = new Dictionary<string, object>
            {
                ["Image"] = visWrapper,
                ["AnomalyMap"] = heatmapWrapper,
                ["AnomalyMask"] = maskWrapper,
                ["AnomalyScore"] = rawScore,
                ["AbnormalAreaRatio"] = effectiveAreaRatio,
                ["IsAnomaly"] = isAnomaly,
                ["DefectCount"] = boxes.Count,
                ["Diagnostics"] = diagnostics
            };
            visWrapper = null;
            heatmapWrapper = null;
            maskWrapper = null;
            return OperatorExecutionOutput.Success(output);
        }
        finally
        {
            maskWrapper?.Dispose();
            heatmapWrapper?.Dispose();
            visWrapper?.Dispose();
            vis?.Dispose();
            heatmap?.Dispose();
            filteredMask?.Dispose();
        }
    }

    public static (int Width, int Height, byte[] LabBytes) ExtractSampleLab(Mat src, UnsupervisedRoiRect? roi)
    {
        using var cropped = ApplyRoiIfConfigured(src, roi);
        using var bgr = EnsureBgr(cropped);
        using var lab = new Mat();
        Cv2.CvtColor(bgr, lab, ColorConversionCodes.BGR2Lab);
        return (lab.Width, lab.Height, ExtractContiguousBytes(lab));
    }

    private static Mat ApplyRoiIfConfigured(Mat src, UnsupervisedRoiRect? roi)
    {
        if (roi == null || roi.Width <= 0 || roi.Height <= 0)
        {
            return src.Clone();
        }

        var x = Math.Clamp(roi.X, 0, Math.Max(0, src.Width - 1));
        var y = Math.Clamp(roi.Y, 0, Math.Max(0, src.Height - 1));
        var w = Math.Clamp(roi.Width, 1, src.Width - x);
        var h = Math.Clamp(roi.Height, 1, src.Height - y);
        using var roiView = new Mat(src, new Rect(x, y, w, h));
        return roiView.Clone();
    }

    private static Mat EnsureBgr(Mat input)
    {
        if (input.Channels() == 3) return input.Clone();
        var bgr = new Mat();
        Cv2.CvtColor(input, bgr, input.Channels() == 4 ? ColorConversionCodes.BGRA2BGR : ColorConversionCodes.GRAY2BGR);
        return bgr;
    }

    private static byte[] ExtractContiguousBytes(Mat mat)
    {
        Mat? owned = null;
        var continuous = mat.IsContinuous() ? mat : (owned = mat.Clone());
        try
        {
            var length = checked((int)(continuous.Total() * continuous.ElemSize()));
            var bytes = new byte[length];
            Marshal.Copy(continuous.Data, bytes, 0, length);
            return bytes;
        }
        finally
        {
            owned?.Dispose();
        }
    }
}
