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
    DisplayName = "统计黄金模板比对",
    Description = "基于多张正常品（OK）图像统计均值与标准差容差包络（Variation Model），自动放宽边界抖动区并高速检出表面缺失、异物、丝印缺陷与错装。",
    CategoryId = OperatorCategoryId.DefectDetection,
    IconName = "variation-model",
    Keywords = new[] { "variation model", "golden template", "统计黄金模板", "模板比对", "无监督", "丝印", "缺陷检测" },
    Version = "1.0.0",
    Tags = new[] { "unsupervised", "variation-model", "defect-detection" }
)]
[OperatorImageContractProvider(typeof(VariationModelImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(VariationModelCore))]
[OperatorParameterRule("ModelPath", RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    ResourceKind = OperatorResourceKind.ModelResource, ReasonCode = "VARIATION_MODEL_PATH_REQUIRED")]
[AlgorithmInfo(
    Name = "统计黄金模板（Variation Model）逐像素自适应容差比对",
    CoreApi = "VariationModelCore (Welford Mean/Std & Median/MAD + Edge Tolerance Dilation) + OpenCvSharp PhaseCorrelate 平移配准与形态学连通域过滤",
    ImplementationStrategy = "从单文件 .cvvar 模板加载经多张 OK 样本学习得到的逐像素均值图与标准差（或 MAD）容差图，内置引用计数文件指纹缓存；推理时自动按模板 ROI 裁剪（如有）、可选执行相位相关平移微对齐，按 |I - μ| > max(AbsThreshold, VarThreshold * σ) 计算超限像素掩码与归一化差异响应，再经形态学去噪和面积过滤输出缺陷列表与可视化结果。",
    TimeComplexity = "O(W*H)（可选相位相关配准额外 O(W*H log(W*H))）",
    TypicalLatency = "纯 CPU 约 1~5 ms（640×480 图像）",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[]
    {
        "标签印刷、丝印字符缺陷、错印、漏印及污损的高速在线比对。",
        "PCB 元件、冲压件、连接器、固定结构件的漏装、多料与外观异常检测（建议配合位置补正或开启相位配准）。"
    },
    UnsuitableUseCases = new[]
    {
        "工件存在大角度旋转或非刚性剧烈形变且上游未做几何对齐的场景。",
        "随机纹理背景且每次成像纹理排布完全不同的材质（请改用 AnomalyDetection 异常检测）。"
    },
    KnownLimitations = new[]
    {
        "内置相位相关配准仅补偿小幅平移偏移，若存在旋转请在上游串联位置补正算子。",
        "推理图像尺寸与模板不一致时会自动缩放对齐至模板尺寸，建议保持采图分辨率一致。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待比对的 8 位灰度或 BGR 彩色检测图像。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "在输入图像上叠加红色缺陷轮廓框、异常分与缺陷计数的可视化结果图像。")]
[OutputPort("DiffMap", "差异热力图", PortDataType.Image, Description = "像素级超限偏差响应渲染的 Turbo 伪彩色热力图。")]
[OutputPort("DefectMask", "缺陷掩码", PortDataType.Image, Description = "经形态学清理与最小面积过滤后的 8 位单通道二值缺陷掩码。")]
[OutputPort("AnomalyScore", "异常分数", PortDataType.Float, Description = "图像级归一化异常得分（0.0~1.0），超过 ScoreThreshold 或存在有效缺陷时判定为异常。")]
[OutputPort("IsAnomaly", "是否异常", PortDataType.Boolean, Description = "异常判定结果：检出有效缺陷连通域且得分达到阈值时返回 true。")]
[OutputPort("DefectCount", "缺陷数量", PortDataType.Integer, Description = "通过最小面积过滤的有效缺陷连通域数量。")]
[OutputPort("DefectArea", "缺陷总面积", PortDataType.Float, Description = "所有有效缺陷连通域的累计像素面积（px²）。")]
[OutputPort("Diagnostics", "诊断信息", PortDataType.Any, Description = "包含模板尺寸、统计模式、平移配准偏移量与生效阈值的结构化诊断字典。")]
[OperatorParam("ModelPath", "模板模型路径", "file", DefaultValue = "", IsRequired = true, Description = "通过无监督模型工作台生成的统计黄金模板文件路径（.cvvar）。")]
[OperatorParam("AbsThreshold", "绝对灰度容差", "double", DefaultValue = 15.0, Min = 1.0, Max = 255.0, Description = "像素允许偏离均值的保底绝对灰度差（1~255，默认 15.0）。")]
[OperatorParam("VarThreshold", "标准差倍率", "double", DefaultValue = 3.0, Min = 0.5, Max = 20.0, Description = "允许偏离标准差（或 MAD）的倍率系数（0.5~20.0，默认 3.0）；调大可进一步降低边界抖动误报。")]
[OperatorParam("ScoreThreshold", "异常判定阈值", "double", DefaultValue = 0.35, Min = 0.01, Max = 1.0, Description = "判定为异常（IsAnomaly=true）的归一化分数门限（0.01~1.0）。")]
[OperatorParam("MinDefectArea", "最小缺陷面积", "int", DefaultValue = 20, Min = 1, Max = 10000000, Description = "保留为有效缺陷的最小连通域像素面积（px²，默认 20）。")]
[OperatorParam("MorphOpenSize", "形态学去噪核", "int", DefaultValue = 3, Min = 0, Max = 31, Description = "二值掩膜开运算去孤立噪点的核边长（0 表示关闭，奇数生效，默认 3）。")]
[OperatorParam("EnablePhaseAlignment", "启用平移微配准", "bool", DefaultValue = true, Description = "推理前是否使用相位相关自动补偿小幅平移偏移（建议开启以抵抗治具微抖动）。")]
[OperatorParam("MaxAlignmentShift", "最大配准偏移(px)", "double", DefaultValue = 24.0, Min = 1.0, Max = 200.0, Description = "相位相关配准允许补偿的最大平移像素数，超限时放弃偏移并记录诊断。")]
public sealed class VariationModelOperator : OperatorBase
{
    private static readonly RefCountedResourceCache<string, VariationModelAsset> ModelCache = new(
        defaultCapacity: 8,
        disposeResource: static _ => { },
        comparer: StringComparer.OrdinalIgnoreCase);

    public VariationModelOperator(ILogger<VariationModelOperator> logger)
        : base(logger)
    {
    }

    public override OperatorType OperatorType => OperatorType.VariationModel;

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
            return OperatorExecutionOutput.Failure("Input image is required for VariationModel inference.");
        }

        if (!TryValidateAndReadParameters(
                @operator,
                out var modelPath,
                out var absThreshold,
                out var varThreshold,
                out var scoreThreshold,
                out var minDefectArea,
                out var morphOpenSize,
                out var enablePhaseAlignment,
                out var maxAlignmentShift,
                out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        var resolvedPath = Path.GetFullPath(modelPath);
        if (!File.Exists(resolvedPath))
        {
            return OperatorExecutionOutput.Failure($"Variation model file not found: {resolvedPath}");
        }

        RefCountedResourceCache<string, VariationModelAsset>.Lease lease;
        try
        {
            var cacheKey = ResourceFingerprint.BuildFileMetadataKey(resolvedPath);
            lease = ModelCache.GetOrAdd(cacheKey, _ => VariationModelCore.Load(resolvedPath));
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure($"Failed to load variation model: {ex.Message}");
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
                EvaluateMat(
                    src,
                    asset,
                    resolvedPath,
                    absThreshold,
                    varThreshold,
                    scoreThreshold,
                    minDefectArea,
                    morphOpenSize,
                    enablePhaseAlignment,
                    maxAlignmentShift,
                    cancellationToken),
                cancellationToken);
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        TryValidateAndReadParameters(@operator, out _, out _, out _, out _, out _, out _, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private bool TryValidateAndReadParameters(
        Operator @operator,
        out string modelPath,
        out double absThreshold,
        out double varThreshold,
        out double scoreThreshold,
        out int minDefectArea,
        out int morphOpenSize,
        out bool enablePhaseAlignment,
        out double maxAlignmentShift,
        out string error)
    {
        modelPath = string.Empty;
        absThreshold = 15.0;
        varThreshold = 3.0;
        scoreThreshold = 0.35;
        minDefectArea = 20;
        morphOpenSize = 3;
        enablePhaseAlignment = true;
        maxAlignmentShift = 24.0;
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
            error = "ModelPath is required for VariationModel.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "AbsThreshold", 15.0, out absThreshold) ||
            !double.IsFinite(absThreshold) || absThreshold < 1.0 || absThreshold > 255.0)
        {
            error = "AbsThreshold must be a finite number between 1.0 and 255.0.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "VarThreshold", 3.0, out varThreshold) ||
            !double.IsFinite(varThreshold) || varThreshold < 0.5 || varThreshold > 20.0)
        {
            error = "VarThreshold must be a finite number between 0.5 and 20.0.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "ScoreThreshold", 0.35, out scoreThreshold) ||
            !double.IsFinite(scoreThreshold) || scoreThreshold < 0.01 || scoreThreshold > 1.0)
        {
            error = "ScoreThreshold must be a finite number between 0.01 and 1.0.";
            return false;
        }

        minDefectArea = GetIntParam(@operator, "MinDefectArea", 20);
        if (minDefectArea < 1)
        {
            error = "MinDefectArea must be >= 1.";
            return false;
        }

        morphOpenSize = GetIntParam(@operator, "MorphOpenSize", 3);
        if (morphOpenSize < 0 || morphOpenSize > 31)
        {
            error = "MorphOpenSize must be between 0 and 31.";
            return false;
        }

        enablePhaseAlignment = GetBoolParam(@operator, "EnablePhaseAlignment", true);
        if (!TryReadStrictDoubleParam(@operator, "MaxAlignmentShift", 24.0, out maxAlignmentShift) ||
            !double.IsFinite(maxAlignmentShift) || maxAlignmentShift < 1.0 || maxAlignmentShift > 200.0)
        {
            error = "MaxAlignmentShift must be a finite number between 1.0 and 200.0.";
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
        VariationModelAsset asset,
        string resolvedModelPath,
        double absThreshold,
        double varThreshold,
        double scoreThreshold,
        int minDefectArea,
        int morphOpenSize,
        bool enablePhaseAlignment,
        double maxAlignmentShift,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var cropped = ApplyRoiIfConfigured(src, asset.Roi);
        using var channelMatched = ConvertToTemplateChannels(cropped, asset.Channels);
        using var resized = channelMatched.Width == asset.Width && channelMatched.Height == asset.Height
            ? channelMatched.Clone()
            : ResizeMat(channelMatched, asset.Width, asset.Height);

        double shiftX = 0.0;
        double shiftY = 0.0;
        double alignmentResponse = 0.0;
        bool alignmentApplied = false;

        using var aligned = enablePhaseAlignment
            ? TryPhaseAlign(resized, asset, maxAlignmentShift, out shiftX, out shiftY, out alignmentResponse, out alignmentApplied)
            : resized.Clone();

        cancellationToken.ThrowIfCancellationRequested();
        var rawBytes = ExtractContiguousBytes(aligned);
        var analysis = VariationModelCore.AnalyzeRawPixels(rawBytes, asset, absThreshold, varThreshold);

        using var rawMask = new Mat(asset.Height, asset.Width, MatType.CV_8UC1);
        Marshal.Copy(analysis.BinaryMask, 0, rawMask.Data, analysis.BinaryMask.Length);

        using var diffFloat = new Mat(asset.Height, asset.Width, MatType.CV_32FC1);
        Marshal.Copy(analysis.NormalizedDiffMap, 0, diffFloat.Data, analysis.NormalizedDiffMap.Length);

        // Mask out unreliable replicated border strips introduced by phase-correlation translation warp.
        if (alignmentApplied)
        {
            ClearReplicatedShiftBorders(rawMask, shiftX, shiftY);
            ClearReplicatedShiftBorders(diffFloat, shiftX, shiftY);
        }

        using var cleanedMask = new Mat();
        if (morphOpenSize >= 2)
        {
            var kSize = morphOpenSize % 2 == 0 ? morphOpenSize + 1 : morphOpenSize;
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(kSize, kSize));
            Cv2.MorphologyEx(rawMask, cleanedMask, MorphTypes.Open, kernel);
        }
        else
        {
            rawMask.CopyTo(cleanedMask);
        }

        Mat? filteredMask = null;
        Mat? diffMap = null;
        Mat? vis = null;
        ImageWrapper? visWrapper = null;
        ImageWrapper? diffWrapper = null;
        ImageWrapper? maskWrapper = null;
        try
        {
            // 连通域过滤（剔除小于 MinDefectArea 的孤立噪点）
            filteredMask = new Mat(asset.Height, asset.Width, MatType.CV_8UC1, Scalar.All(0));
            var defectBoxes = new List<Rect>();
            double totalDefectArea = 0.0;

            Cv2.FindContours(cleanedMask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            for (var i = 0; i < contours.Length; i++)
            {
                if ((i & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                var area = Cv2.ContourArea(contours[i]);
                if (area >= minDefectArea)
                {
                    totalDefectArea += area;
                    defectBoxes.Add(Cv2.BoundingRect(contours[i]));
                    Cv2.DrawContours(filteredMask, contours, i, Scalar.All(255), thickness: -1);
                }
            }

            // Recompute anomaly score exclusively over surviving filtered defect pixels so filtered-out isolated noise cannot inflate score.
            var effectiveScore = ComputeFilteredAnomalyScore(diffFloat, filteredMask, defectBoxes.Count);
            var isAnomaly = defectBoxes.Count > 0 && effectiveScore >= scoreThreshold;

            // 渲染热力图 DiffMap
            using var diff8U = new Mat();
            diffFloat.ConvertTo(diff8U, MatType.CV_8UC1, 255.0);
            diffMap = new Mat();
            Cv2.ApplyColorMap(diff8U, diffMap, ColormapTypes.Turbo);

            // 渲染可视化叠加图
            vis = new Mat();
            if (aligned.Channels() == 1)
            {
                Cv2.CvtColor(aligned, vis, ColorConversionCodes.GRAY2BGR);
            }
            else
            {
                aligned.CopyTo(vis);
            }

            foreach (var box in defectBoxes)
            {
                Cv2.Rectangle(vis, box, new Scalar(0, 0, 255), 2);
            }

            var statusColor = isAnomaly ? new Scalar(0, 0, 255) : new Scalar(0, 200, 0);
            var labelText = $"{(isAnomaly ? "NG" : "OK")} Score:{effectiveScore:F3} Defects:{defectBoxes.Count}";
            Cv2.PutText(vis, labelText, new Point(10, 26), HersheyFonts.HersheySimplex, 0.65, statusColor, 2);

            var diagnostics = new Dictionary<string, object>
            {
                ["ModelPath"] = resolvedModelPath,
                ["TemplateWidth"] = asset.Width,
                ["TemplateHeight"] = asset.Height,
                ["Channels"] = asset.Channels,
                ["EstimationMode"] = asset.EstimationMode,
                ["TrainingImageCount"] = asset.TrainingImageCount,
                ["AbsThreshold"] = absThreshold,
                ["VarThreshold"] = varThreshold,
                ["ScoreThreshold"] = scoreThreshold,
                ["MinDefectArea"] = minDefectArea,
                ["MaxDeviationRatio"] = analysis.MaxDeviationRatio,
                ["AlignmentApplied"] = alignmentApplied,
                ["AlignmentShiftX"] = shiftX,
                ["AlignmentShiftY"] = shiftY,
                ["AlignmentResponse"] = alignmentResponse
            };

            visWrapper = new ImageWrapper(vis);
            vis = null;
            diffWrapper = new ImageWrapper(diffMap);
            diffMap = null;
            maskWrapper = new ImageWrapper(filteredMask);
            filteredMask = null;

            var output = new Dictionary<string, object>
            {
                ["Image"] = visWrapper,
                ["DiffMap"] = diffWrapper,
                ["DefectMask"] = maskWrapper,
                ["AnomalyScore"] = effectiveScore,
                ["IsAnomaly"] = isAnomaly,
                ["DefectCount"] = defectBoxes.Count,
                ["DefectArea"] = totalDefectArea,
                ["Diagnostics"] = diagnostics
            };
            visWrapper = null;
            diffWrapper = null;
            maskWrapper = null;
            return OperatorExecutionOutput.Success(output);
        }
        finally
        {
            maskWrapper?.Dispose();
            diffWrapper?.Dispose();
            visWrapper?.Dispose();
            vis?.Dispose();
            diffMap?.Dispose();
            filteredMask?.Dispose();
        }
    }

    private static float ComputeFilteredAnomalyScore(Mat diffFloat, Mat filteredMask, int defectCount)
    {
        if (defectCount <= 0)
        {
            return 0f;
        }

        Cv2.MinMaxLoc(diffFloat, out _, out double peakScore, out _, out _, filteredMask);
        var meanScore = Cv2.Mean(diffFloat, filteredMask).Val0;
        if (!double.IsFinite(peakScore) || !double.IsFinite(meanScore) || peakScore <= 0.0)
        {
            return 0f;
        }

        return (float)Math.Clamp(peakScore * 0.75 + meanScore * 0.25, 0.0, 1.0);
    }

    private static void ClearReplicatedShiftBorders(Mat target, double shiftX, double shiftY)
    {
        var width = target.Width;
        var height = target.Height;
        var left = Math.Clamp((int)Math.Ceiling(Math.Max(0.0, shiftX)), 0, width);
        var right = Math.Clamp((int)Math.Ceiling(Math.Max(0.0, -shiftX)), 0, width);
        var top = Math.Clamp((int)Math.Ceiling(Math.Max(0.0, shiftY)), 0, height);
        var bottom = Math.Clamp((int)Math.Ceiling(Math.Max(0.0, -shiftY)), 0, height);

        if (left > 0)
        {
            using var strip = new Mat(target, new Rect(0, 0, left, height));
            strip.SetTo(Scalar.All(0));
        }

        if (right > 0)
        {
            using var strip = new Mat(target, new Rect(width - right, 0, right, height));
            strip.SetTo(Scalar.All(0));
        }

        if (top > 0)
        {
            using var strip = new Mat(target, new Rect(0, 0, width, top));
            strip.SetTo(Scalar.All(0));
        }

        if (bottom > 0)
        {
            using var strip = new Mat(target, new Rect(0, height - bottom, width, bottom));
            strip.SetTo(Scalar.All(0));
        }
    }

    public static byte[] PrepareSampleBytes(Mat src, int targetWidth, int targetHeight, int targetChannels, UnsupervisedRoiRect? roi, Mat? referenceGrayForAlignment)
    {
        using var cropped = ApplyRoiIfConfigured(src, roi);
        using var matched = ConvertToTemplateChannels(cropped, targetChannels);
        using var resized = matched.Width == targetWidth && matched.Height == targetHeight
            ? matched.Clone()
            : ResizeMat(matched, targetWidth, targetHeight);

        if (referenceGrayForAlignment != null && !referenceGrayForAlignment.Empty())
        {
            using var refZeroMean = new Mat();
            Cv2.Subtract(referenceGrayForAlignment, Cv2.Mean(referenceGrayForAlignment), refZeroMean);
            using var gray = ToGray32F(resized);
            Cv2.Subtract(gray, Cv2.Mean(gray), gray);
            using var hannWindow = new Mat();
            Cv2.CreateHanningWindow(hannWindow, refZeroMean.Size(), MatType.CV_32FC1);
            var shift = Cv2.PhaseCorrelate(refZeroMean, gray, hannWindow, out var response);
            var dist = Math.Sqrt(shift.X * shift.X + shift.Y * shift.Y);
            if (response > 0.15 && dist > 0.25 && dist <= 32.0)
            {
                using var affine = new Mat(2, 3, MatType.CV_64FC1);
                affine.Set(0, 0, 1.0);
                affine.Set(0, 1, 0.0);
                affine.Set(0, 2, -shift.X);
                affine.Set(1, 0, 0.0);
                affine.Set(1, 1, 1.0);
                affine.Set(1, 2, -shift.Y);
                using var warped = new Mat();
                Cv2.WarpAffine(resized, warped, affine, new Size(targetWidth, targetHeight), InterpolationFlags.Linear, BorderTypes.Replicate);
                return ExtractContiguousBytes(warped);
            }
        }

        return ExtractContiguousBytes(resized);
    }

    internal static Mat CreateReferenceGray32F(Mat src, int targetWidth, int targetHeight, UnsupervisedRoiRect? roi)
    {
        using var cropped = ApplyRoiIfConfigured(src, roi);
        using var gray8 = ConvertToTemplateChannels(cropped, 1);
        using var resized = gray8.Width == targetWidth && gray8.Height == targetHeight
            ? gray8.Clone()
            : ResizeMat(gray8, targetWidth, targetHeight);
        var gray32 = new Mat();
        resized.ConvertTo(gray32, MatType.CV_32FC1);
        return gray32;
    }

    private static Mat TryPhaseAlign(
        Mat input,
        VariationModelAsset asset,
        double maxShift,
        out double shiftX,
        out double shiftY,
        out double response,
        out bool applied)
    {
        shiftX = 0;
        shiftY = 0;
        response = 0;
        applied = false;

        try
        {
            using var refGray = BuildMeanGray32F(asset);
            using var curGray = ToGray32F(input);
            Cv2.Subtract(refGray, Cv2.Mean(refGray), refGray);
            Cv2.Subtract(curGray, Cv2.Mean(curGray), curGray);
            using var hannWindow = new Mat();
            Cv2.CreateHanningWindow(hannWindow, refGray.Size(), MatType.CV_32FC1);
            var shift = Cv2.PhaseCorrelate(refGray, curGray, hannWindow, out response);
            var dist = Math.Sqrt(shift.X * shift.X + shift.Y * shift.Y);
            if (response >= 0.15 && dist > 0.25 && dist <= maxShift)
            {
                shiftX = -shift.X;
                shiftY = -shift.Y;
                using var affine = new Mat(2, 3, MatType.CV_64FC1);
                affine.Set(0, 0, 1.0);
                affine.Set(0, 1, 0.0);
                affine.Set(0, 2, shiftX);
                affine.Set(1, 0, 0.0);
                affine.Set(1, 1, 1.0);
                affine.Set(1, 2, shiftY);
                var warped = new Mat();
                Cv2.WarpAffine(input, warped, affine, new Size(asset.Width, asset.Height), InterpolationFlags.Linear, BorderTypes.Replicate);
                applied = true;
                return warped;
            }
        }
        catch
        {
            // 配准异常时安全回退未配准原图
        }

        return input.Clone();
    }

    private static Mat BuildMeanGray32F(VariationModelAsset asset)
    {
        var gray = new Mat(asset.Height, asset.Width, MatType.CV_32FC1);
        if (asset.Channels == 1)
        {
            Marshal.Copy(asset.MeanPixels, 0, gray.Data, asset.MeanPixels.Length);
            return gray;
        }

        var count = asset.Width * asset.Height;
        var grayData = new float[count];
        for (var i = 0; i < count; i++)
        {
            var o = i * 3;
            grayData[i] = 0.114f * asset.MeanPixels[o] + 0.587f * asset.MeanPixels[o + 1] + 0.299f * asset.MeanPixels[o + 2];
        }

        Marshal.Copy(grayData, 0, gray.Data, grayData.Length);
        return gray;
    }

    private static Mat ToGray32F(Mat input)
    {
        using var gray8 = input.Channels() == 1 ? input.Clone() : ConvertToTemplateChannels(input, 1);
        var gray32 = new Mat();
        gray8.ConvertTo(gray32, MatType.CV_32FC1);
        return gray32;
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

    private static Mat ConvertToTemplateChannels(Mat input, int targetChannels)
    {
        if (targetChannels == 1)
        {
            if (input.Channels() == 1) return input.Clone();
            var gray = new Mat();
            Cv2.CvtColor(input, gray, input.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
            return gray;
        }

        if (input.Channels() == 3) return input.Clone();
        var bgr = new Mat();
        Cv2.CvtColor(input, bgr, input.Channels() == 1 ? ColorConversionCodes.GRAY2BGR : ColorConversionCodes.BGRA2BGR);
        return bgr;
    }

    private static Mat ResizeMat(Mat input, int width, int height)
    {
        var dst = new Mat();
        Cv2.Resize(input, dst, new Size(width, height), 0, 0, InterpolationFlags.Area);
        return dst;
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
